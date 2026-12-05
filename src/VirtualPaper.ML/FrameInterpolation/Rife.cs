using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;
using VirtualPaper.Common;
using VirtualPaper.ML.Inference;
using VirtualPaper.ML.FrameInterpolation.Interfaces;

namespace VirtualPaper.ML.FrameInterpolation;

public sealed class Rife(InferenceDevicePolicy policy) : InferenceModel(policy), IFrameInterpolator {
    public Rife() : this(new()) { }

    public void LoadModel(string? path = null) {
        lock (_loadLock) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_session != null) return;
            string model = path ?? Path.Combine(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..")),
                Constants.WorkingDir.ML_FrameInterpolation_AI_Models, Utils.Fields.ModelName);
            if (!File.Exists(model)) throw new FileNotFoundException("The bundled RIFE model is missing.", model);
            var session = new OnnxInferenceSession(model, () => new SessionOptions {
                EnableCpuMemArena = false, EnableMemoryPattern = false,
                IntraOpNumThreads = Math.Min(4, Environment.ProcessorCount)
            }, DevicePolicy, ReportInferenceState);
            try {
                var input = session.InputMetadata.Single();
                if (input.Value.ElementType != typeof(float) || input.Value.Dimensions.Length != 4 || input.Value.Dimensions[1] != 11)
                    throw new InvalidDataException("The RIFE model has an incompatible input layout.");
                _inputName = input.Key;
                _outputs = session.OutputMetadata.Keys.ToArray();
                _session = session;
            }
            catch { session.Dispose(); throw; }
        }
    }

    public Mat Interpolate(Mat before, Mat after, float time, CancellationToken token = default) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        if (!float.IsFinite(time) || time is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(time));
        if (before.Empty() || before.Size() != after.Size() || before.Type() != MatType.CV_8UC3 || after.Type() != MatType.CV_8UC3)
            throw new ArgumentException("Interpolation requires two BGR frames with identical dimensions.");
        if (time == 0) return before.Clone();
        if (time == 1) return after.Clone();
        _inferenceGate.Wait(token);
        try {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var session = _session ?? throw new InvalidOperationException("The RIFE model has not been loaded.");
            return session.Execute(() => InterpolateCore(session, before, after, time, token), token);
        }
        finally { _inferenceGate.Release(); }
    }

    private unsafe Mat InterpolateCore(OnnxInferenceSession session, Mat before, Mat after, float time, CancellationToken token) {
        int width = (before.Width + 31) / 32 * 32, height = (before.Height + 31) / 32 * 32;
        int pixels = checked(width * height), length = checked(pixels * 11);
        // 每个模型只复用当前尺寸的一份输入，避免每帧大数组分配，也不把大帧长期留在全局 ArrayPool
        if (_inputBuffer?.Length != length) _inputBuffer = GC.AllocateUninitializedArray<float>(length);
        float[] buffer = _inputBuffer;
        // 11 个平面：两帧 RGB、时间点、归一化 XY 网格、XY 位移倍率
        // 右边和底部复制边缘像素补齐到 32，推理后裁回原尺寸
        for (int y = 0; y < height; y++) {
            token.ThrowIfCancellationRequested();
            byte* first = (byte*)before.Ptr(Math.Min(y, before.Height - 1));
            byte* second = (byte*)after.Ptr(Math.Min(y, after.Height - 1));
            for (int x = 0; x < width; x++) {
                int index = y * width + x, source = Math.Min(x, before.Width - 1) * 3;
                for (int channel = 0; channel < 3; channel++) {
                    buffer[channel * pixels + index] = first[source + 2 - channel] / 255f;
                    buffer[(channel + 3) * pixels + index] = second[source + 2 - channel] / 255f;
                }
                buffer[6 * pixels + index] = time;
                buffer[7 * pixels + index] = 2f * x / (width - 1) - 1;
                buffer[8 * pixels + index] = 2f * y / (height - 1) - 1;
                buffer[9 * pixels + index] = 2f / (width - 1);
                buffer[10 * pixels + index] = 2f / (height - 1);
            }
        }
        using var options = new RunOptions();
        using var cancellation = token.Register(() => options.Terminate = true);
        try {
            var tensor = new DenseTensor<float>(buffer.AsMemory(0, length), [1, 11, height, width]);
            using var results = session.Run([NamedOnnxValue.CreateFromTensor(_inputName, tensor)], _outputs, options);
            token.ThrowIfCancellationRequested();
            var output = results[0].AsTensor<float>();
            if (!output.Dimensions.SequenceEqual(new[] { 1, 3, height, width }))
                throw new InvalidDataException("The RIFE model returned an invalid frame.");
            var values = ((DenseTensor<float>)output).Buffer.Span;
            var frame = new Mat(before.Height, before.Width, MatType.CV_8UC3);
            try {
                for (int y = 0; y < frame.Height; y++) {
                    token.ThrowIfCancellationRequested();
                    byte* row = (byte*)frame.Ptr(y);
                    for (int x = 0; x < frame.Width; x++) {
                        int index = y * width + x;
                        for (int channel = 0; channel < 3; channel++) {
                            float value = values[(2 - channel) * pixels + index];
                            if (!float.IsFinite(value)) throw new InvalidDataException("RIFE returned a non-finite pixel.");
                            row[x * 3 + channel] = (byte)Math.Clamp(MathF.Round(value * 255), 0, 255);
                        }
                    }
                }
                return frame;
            }
            catch { frame.Dispose(); throw; }
        }
        catch (OnnxRuntimeException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
    }

    public void Dispose() {
        _inferenceGate.Wait();
        try {
            lock (_loadLock) {
                if (_disposed) return;
                _disposed = true;
                _session?.Dispose(); _session = null;
                _inputBuffer = null;
            }
        }
        finally { _inferenceGate.Release(); }
    }

    private readonly Lock _loadLock = new();
    private OnnxInferenceSession? _session;
    private string _inputName = string.Empty;
    private string[] _outputs = [];
    private bool _disposed;
    private readonly SemaphoreSlim _inferenceGate = new(1, 1);
    private float[]? _inputBuffer;
}
