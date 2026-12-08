using System.Buffers;
using System.Runtime.CompilerServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.ML.Inference;
using VirtualPaper.ML.SuperResolution.Interfaces;

namespace VirtualPaper.ML.SuperResolution {
    /// <summary>图片与视频帧共用的 Real-ESRGAN 推理模型</summary>
    public class Realesrgan : InferenceModel, ISuperResolutionModel {
        public string ModelPath { get; private set; } = null!;

        public Realesrgan() : this(new InferenceDevicePolicy()) { }
        public Realesrgan(InferenceDevicePolicy policy, string? modelName = null) : base(policy) {
            _modelName = modelName ?? Utils.Fields.ModelName;
        }

        public void LoadModel(string? path = null) {
            lock (_loadLock) LoadModelCore(path);
        }

        private void LoadModelCore(string? path) {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_isLoaded) {
                ArcLog.GetLogger<Realesrgan>().Info("Model already loaded, skipping.");
                return;
            }

            ModelPath = path ?? Path.Combine(
                Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..")),
                Constants.WorkingDir.ML_SuperResolution_AI_Models,
                _modelName);

            if (!File.Exists(ModelPath))
                throw new FileNotFoundException($"Model file not found: {ModelPath}");

            _session?.Dispose();
            // 将每个 Run() 的 intra-op 线程数按并行 Tile 数等比分配：
            // MaxParallelTiles 个 Tile 同时推理时，合计仍恰好占满全部 CPU 核心，不互相争抢。
            var session = new OnnxInferenceSession(ModelPath, () => new SessionOptions {
                EnableCpuMemArena = false,
                EnableMemoryPattern = false,
                IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / MaxParallelTiles)
            }, DevicePolicy, ReportInferenceState);
            try {
                _inputName = session.InputMetadata.Keys.First();
                _outputNames = session.OutputMetadata.Keys.ToList();
                ArcLog.GetLogger<Realesrgan>().Info($"Real-ESRGAN Model version: {session.ModelMetadata.Version}");
                _session = session;
                _isLoaded = true;
            }
            catch { session.Dispose(); throw; }
        }

        /// <summary>输入为借用的 BGR 帧，返回由调用方释放的新帧，不改写输入</summary>
        public Mat Run(Mat input, uint targetWidth, uint targetHeight, CancellationToken ct = default) {
            ct.ThrowIfCancellationRequested();
            if (input.Empty() || input.Type() != MatType.CV_8UC3) throw new ArgumentException("An 8-bit BGR image is required.", nameof(input));
            if (!SuperResolutionSizing.TryGetTargetSize(targetWidth, targetHeight, 1, out _, out _))
                throw new ArgumentOutOfRangeException(nameof(targetWidth));
            var session = _session ?? throw new InvalidOperationException("ONNX Session is not initialized.");
            return session.Execute(() => RunCore(session, input, targetWidth, targetHeight, ct), ct);
        }

        private Mat RunCore(OnnxInferenceSession session, Mat input, uint targetWidth, uint targetHeight, CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            var tileInfos = BuildTiles(input.Width, input.Height);
            var dimensions = session.InputMetadata[_inputName].Dimensions;
            int fixedHeight = dimensions[2], fixedWidth = dimensions[3];
            bool sampleDirectly = CanSampleTilesDirectly(input.Width, input.Height, (int)targetWidth, (int)targetHeight);
            Mat? output = sampleDirectly ? new Mat((int)targetHeight, (int)targetWidth, MatType.CV_8UC3) : null;
            using var runOptions = new RunOptions();
            using var ctRegistration = ct.Register(() => runOptions.Terminate = true);
            try {
                // 每个工作线程借用自己的张量缓冲；DirectML 同一会话仍只允许一个 Run
                Parallel.ForEach(tileInfos, new ParallelOptions {
                    MaxDegreeOfParallelism = session.IsGpu ? 1 : MaxParallelTiles,
                    CancellationToken = ct
                }, () => ArrayPool<float>.Shared.Rent(TileSize * TileSize * 3), (tile, _, buffer) => {
                    var destination = GetOutputRegion(tile, input.Width, input.Height, (int)targetWidth, (int)targetHeight);
                    // 无目标采样点的块不必执行推理
                    if (sampleDirectly && (destination.Width == 0 || destination.Height == 0)) return buffer;
                    int width = GetTileInputLength(tile.ExClamped - tile.SxClamped, fixedWidth);
                    int height = GetTileInputLength(tile.EyClamped - tile.SyClamped, fixedHeight);
                    PackInput(input, tile, width, height, buffer);
                    var tensor = new DenseTensor<float>(buffer.AsMemory(0, width * height * 3), [1, 3, height, width]);
                    var inputs = new[] { NamedOnnxValue.CreateFromTensor(_inputName, tensor) };
                    try {
                        using var results = session.Run(inputs, _outputNames, runOptions);
                        var result = (DenseTensor<float>)results[0].AsTensor<float>();
                        if (output == null) {
                            var native = new Mat(input.Height * (result.Dimensions[2] / height),
                                input.Width * (result.Dimensions[3] / width), MatType.CV_8UC3);
                            if (Interlocked.CompareExchange(ref output, native, null) != null) native.Dispose();
                        }
                        if (!sampleDirectly) destination = GetOutputRegion(tile, input.Width, input.Height, output.Width, output.Height);
                        WriteOutput(result, tile, width, height, input.Width, input.Height, output, destination, ct);
                    }
                    catch (OnnxRuntimeException) when (ct.IsCancellationRequested) {
                        // 原生 Run 被终止后，由 Parallel.ForEach 统一抛出取消异常
                    }
                    return buffer;
                }, buffer => ArrayPool<float>.Shared.Return(buffer, clearArray: false));
                ct.ThrowIfCancellationRequested();
                if (output == null) throw new InvalidOperationException("No super-resolution tiles were processed.");
                if (output.Width == targetWidth && output.Height == targetHeight) {
                    var result = output; output = null; return result;
                }
                var resized = new Mat();
                try {
                    Cv2.Resize(output, resized, new Size((int)targetWidth, (int)targetHeight), 0, 0, InterpolationFlags.Linear);
                    return resized;
                }
                catch { resized.Dispose(); throw; }
            }
            finally { output?.Dispose(); }
        }

        // 块边界必须落在目标像素之间；否则一个目标像素会混合两块各自的预测，需保留原生拼接再缩放
        // 常用 1×、2×、4× 和边界对齐的分辨率档位可直接采样
        internal static bool CanSampleTilesDirectly(int width, int height, int targetWidth, int targetHeight) {
            const int step = TileSize - 2 * TileOverlap;
            return (width <= step || (long)step * targetWidth % width == 0)
                && (height <= step || (long)step * targetHeight % height == 0);
        }

        // 动态边缘块保留复制上下文，再按 32 像素对齐，避免缩短填充后影响图像右侧和底部
        // 单块上限和内部重叠保持不变，不为提速增加单块显存峰值
        // 固定尺寸模型继续使用其声明的输入尺寸
        internal static int GetTileInputLength(int contextLength, int fixedLength = 0) => fixedLength > 0
            ? fixedLength : Math.Min(TileSize, (contextLength + TileEdgePadding + TileAlignment - 1) / TileAlignment * TileAlignment);

        private static unsafe void PackInput(Mat input, TileInfo tile, int width, int height, float[] buffer) {
            int contextWidth = tile.ExClamped - tile.SxClamped, contextHeight = tile.EyClamped - tile.SyClamped;
            int channelSize = width * height;
            for (int y = 0; y < height; y++) {
                byte* row = (byte*)input.Data + (tile.SyClamped + Math.Min(y, contextHeight - 1)) * input.Step();
                for (int x = 0; x < width; x++) {
                    int source = (tile.SxClamped + Math.Min(x, contextWidth - 1)) * 3, index = y * width + x;
                    buffer[index] = row[source + 2] / 255f;
                    buffer[channelSize + index] = row[source + 1] / 255f;
                    buffer[2 * channelSize + index] = row[source] / 255f;
                }
            }
        }

        // 用目标像素中心划分写入范围，非整数倍率或缩小到很少像素时也不会漏写或重叠
        internal static Rect GetOutputRegion(TileInfo tile, int sourceWidth, int sourceHeight, int targetWidth, int targetHeight) {
            static int Boundary(int position, int source, int target) =>
                Math.Clamp((int)Math.Ceiling(position * (double)target / source - 0.5), 0, target);
            int left = Boundary(tile.OutputX, sourceWidth, targetWidth), top = Boundary(tile.OutputY, sourceHeight, targetHeight);
            int right = Boundary(tile.OutputX + tile.OutputWidth, sourceWidth, targetWidth);
            int bottom = Boundary(tile.OutputY + tile.OutputHeight, sourceHeight, targetHeight);
            return new(left, top, right - left, bottom - top);
        }

        private static unsafe void WriteOutput(DenseTensor<float> tensor, TileInfo tile, int inputWidth, int inputHeight,
            int sourceWidth, int sourceHeight, Mat output, Rect destination, CancellationToken token) {
            int width = tensor.Dimensions[3], height = tensor.Dimensions[2];
            if (width % inputWidth != 0 || height % inputHeight != 0 || width < inputWidth || height < inputHeight)
                throw new InvalidDataException("The super-resolution model returned an unsupported output size.");
            int scaleX = width / inputWidth, scaleY = height / inputHeight, channelSize = width * height;
            int nativeWidth = sourceWidth * scaleX, nativeHeight = sourceHeight * scaleY;
            ReadOnlySpan<float> values = tensor.Buffer.Span;
            // 原生倍率直接交错写入 BGR；较小输出只读取最终双线性采样用到的像素
            // 不再分配、转换和拼接完整的原生 4× 图，模型本身仍按原生倍率推理
            int stepX = nativeWidth / output.Width, stepY = nativeHeight / output.Height;
            bool integerSampling = nativeWidth % output.Width == 0 && nativeHeight % output.Height == 0
                && stepX % 2 == stepY % 2;
            if (integerSampling) {
                // 常用 1×、2× 输出对应原生 4× 的偶数步长，直接取相邻四点的均值
                // 奇数步长的像素中心恰好落在一个原生像素上；原生倍率也复用这一分支
                bool average = stepX % 2 == 0;
                int left = destination.X * stepX + (stepX - 1) / 2 - tile.SxClamped * scaleX;
                int top = destination.Y * stepY + (stepY - 1) / 2 - tile.SyClamped * scaleY;
                for (int y = 0; y < destination.Height; y++) {
                    token.ThrowIfCancellationRequested();
                    byte* row = (byte*)output.Data + (destination.Y + y) * output.Step() + destination.X * 3;
                    for (int x = 0; x < destination.Width; x++) {
                        int index = (top + y * stepY) * width + left + x * stepX;
                        if (average) {
                            row[x * 3] = AverageFour(values, 2 * channelSize + index, width);
                            row[x * 3 + 1] = AverageFour(values, channelSize + index, width);
                            row[x * 3 + 2] = AverageFour(values, index, width);
                        }
                        else {
                            row[x * 3] = ToByte(values[2 * channelSize + index]);
                            row[x * 3 + 1] = ToByte(values[channelSize + index]);
                            row[x * 3 + 2] = ToByte(values[index]);
                        }
                    }
                }
                return;
            }
            var horizontal = CreateSamples(destination.X, destination.Width, nativeWidth, output.Width, tile.SxClamped * scaleX);
            var vertical = CreateSamples(destination.Y, destination.Height, nativeHeight, output.Height, tile.SyClamped * scaleY);
            for (int y = 0; y < destination.Height; y++) {
                token.ThrowIfCancellationRequested();
                byte* row = (byte*)output.Data + (destination.Y + y) * output.Step() + destination.X * 3;
                var sy = vertical[y];
                for (int x = 0; x < destination.Width; x++) {
                    var sx = horizontal[x];
                    int a = sy.First * width + sx.First, b = sy.First * width + sx.Second;
                    int c = sy.Second * width + sx.First, d = sy.Second * width + sx.Second;
                    row[x * 3] = Interpolate(values, 2 * channelSize, a, b, c, d, sx.Weight, sy.Weight);
                    row[x * 3 + 1] = Interpolate(values, channelSize, a, b, c, d, sx.Weight, sy.Weight);
                    row[x * 3 + 2] = Interpolate(values, 0, a, b, c, d, sx.Weight, sy.Weight);
                }
            }
        }

        private readonly record struct OutputSample(int First, int Second, float Weight);

        private static OutputSample[] CreateSamples(int start, int count, int nativeLength, int targetLength, int origin) {
            var samples = new OutputSample[count];
            for (int i = 0; i < count; i++) {
                double position = Math.Clamp((start + i + 0.5) * nativeLength / targetLength - 0.5, 0, nativeLength - 1);
                int first = (int)position;
                samples[i] = new(first - origin, Math.Min(first + 1, nativeLength - 1) - origin, (float)(position - first));
            }
            return samples;
        }

        // 先按原链路截断为 8 位，再插值；结果与 OpenCV Linear 的舍入最多相差一个色阶
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte Interpolate(ReadOnlySpan<float> values, int channel, int a, int b, int c, int d, float x, float y) {
            float top = ToByte(values[channel + a]) * (1 - x) + ToByte(values[channel + b]) * x;
            float bottom = ToByte(values[channel + c]) * (1 - x) + ToByte(values[channel + d]) * x;
            return (byte)MathF.Round(top * (1 - y) + bottom * y);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte AverageFour(ReadOnlySpan<float> values, int index, int width) =>
            (byte)((ToByte(values[index]) + ToByte(values[index + 1])
                + ToByte(values[index + width]) + ToByte(values[index + width + 1]) + 2) / 4);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte ToByte(float value) => (byte)(Math.Clamp(value, 0f, 1f) * 255f);

        #region IDisposable

        private bool _isDisposed;

        protected virtual void Dispose(bool disposing) {
            lock (_loadLock) {
                if (!_isDisposed) {
                    if (disposing) {
                        _session?.Dispose();
                        _session = null;
                        _isLoaded = false;
                    }
                    _isDisposed = true;
                }
            }
        }

        public void Dispose() {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        #endregion

        // ── 配置常量（只读，无状态）──────────────────────────────────────────
        /// <summary>每个 Tile 的最大输入尺寸（像素），边缘块可按模型约束缩小</summary>
        private const int TileSize = 512;
        private const int TileAlignment = 32;
        private const int TileEdgePadding = 64;
        /// <summary>Tile 边缘 overlap 宽度（输入像素）。防止拼接处产生明显接缝。</summary>
        private const int TileOverlap = 16;
        /// <summary>
        /// 最大并行 Tile 数。ONNX intra-op 线程按 ProcessorCount / MaxParallelTiles 分配，
        /// 使得所有并行 Tile 合计恰好占满全部 CPU 核心。
        /// 若遇到内存压力，可调低此值。
        /// </summary>
        private const int MaxParallelTiles = 2;

        internal static TileInfo[] BuildTiles(int width, int height) {
            int step = TileSize - 2 * TileOverlap;
            int columns = (width + step - 1) / step;
            int rows = (height + step - 1) / step;
            var tiles = new TileInfo[columns * rows];
            for (int y = 0; y < rows; y++) {
                for (int x = 0; x < columns; x++) {
                    int sx = x * step - TileOverlap;
                    int sy = y * step - TileOverlap;
                    int left = Math.Max(0, sx), top = Math.Max(0, sy);
                    int right = Math.Min(width, sx + TileSize), bottom = Math.Min(height, sy + TileSize);
                    // Input context may reach the image edge before the last tile.
                    // Output ownership always follows the fixed step, with only the last tile shortened.
                    tiles[y * columns + x] = new(sx, sy, left, top, right, bottom,
                        Math.Min(step, width - x * step), Math.Min(step, height - y * step));
                }
            }
            return tiles;
        }

        // ── 辅助结构（值类型，无状态）────────────────────────────────────────
        internal readonly struct TileInfo(
            int sx, int sy,
            int sxClamped, int syClamped,
            int exClamped, int eyClamped, int outputWidth, int outputHeight) {
            public readonly int Sx = sx;
            public readonly int Sy = sy;
            public readonly int SxClamped = sxClamped;
            public readonly int SyClamped = syClamped;
            public readonly int ExClamped = exClamped;
            public readonly int EyClamped = eyClamped;
            public int OutputX => Sx + TileOverlap;
            public int OutputY => Sy + TileOverlap;
            public readonly int OutputWidth = outputWidth;
            public readonly int OutputHeight = outputHeight;
        }

        // ── 模型实例字段（仅 LoadModel 写入，之后只读）──────────────────────
        // 所有 Run 调用的可变状态（output、runOptions 等）均为方法内局部变量，
        // 确保并发或串行的多次调用之间完全隔离，不存在数据污染风险。
        private readonly object _loadLock = new();
        private OnnxInferenceSession? _session;
        private string _inputName = string.Empty;
        private IReadOnlyList<string> _outputNames = [];
        private volatile bool _isLoaded;
        private readonly string _modelName;
    }
}

/*
 * 超分辨率模式下文件体积的预期
 *  QualityRestore 模式（倍率 = 1）：分辨率不变，体积可能比原始 更小（去噪后压缩率更高）
 *  SuperResolution 模式（2x / 4x）：分辨率放大，体积通常会 更大，但如果原图本身噪点很多，偶尔也可能接近原图大小
 */
