using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.IntelligentPanel.ViewModels;
using VirtualPaper.ML.StyleTransfer.Interfaces;
using VirtualPaper.ML.SuperResolution;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.ML.Inference;
using VirtualPaper.ML.FrameInterpolation.Interfaces;
using VirtualPaper.ML.SuperResolution.Video;
using VirtualPaper.ML.SuperResolution.Video.Interfaces;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.UIComponent.Utils.PanelBus.WpSettingsArgs;

namespace VirtualPaper.UI.Test.T_Intelligent;

[TestClass]
[DoNotParallelize]
public class TaskExecutionTests {
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task PreviewButton_IsDisabledAndShowsBusyStateUntilOpeningCompletes_ThenCanRetry(bool style, bool fail) {
        await using var fixture = new Fixture(style);
        var item = fixture.Add();
        await item.Execution.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.IsTrue(item.IsCompleted);
        var command = item is StyleTransferTaskItem styled ? styled.PreviewCommand! : ((SuperResolutionTaskItem)item).PreviewCommand!;
        var opening = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        PanelMessageCenter.RegisterAction<PreviewFileArgs, bool>(PanelContracts.WpSettings.Id,
            PanelContracts.WpSettings.Action_PreviewFile, _ => { calls++; return calls == 1 ? opening.Task : Task.FromResult(true); });
        try {
            Assert.IsTrue(command.CanExecute(null));
            command.Execute(null);
            Assert.IsTrue(item.IsOpeningPreview); Assert.AreEqual(0d, item.PreviewTextOpacity);
            Assert.IsFalse(command.CanExecute(null));
            command.Execute(null);
            Assert.AreEqual(1, calls);
            if (fail) opening.TrySetException(new IOException("Controlled preview opening failure."));
            else opening.TrySetResult(true);
            await WaitAsync(() => !item.IsOpeningPreview);
            Assert.AreEqual(1d, item.PreviewTextOpacity); Assert.IsTrue(command.CanExecute(null));
            command.Execute(null);
            await WaitAsync(() => calls == 2 && !item.IsOpeningPreview);
        }
        finally {
            opening.TrySetResult(false);
            PanelMessageCenter.UnregisterAction(PanelContracts.WpSettings.Id, PanelContracts.WpSettings.Action_PreviewFile);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OneTimesImage_SkipsInferenceAndKeepsOriginalEncodingAndAlpha(bool readOnlySource) {
        await using var fixture = new Fixture(style: false);
        fixture.Engine.FailureStage = "load";
        var item = fixture.Add(scale: 1, readOnlySource: readOnlySource);
        await item.Execution.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.IsTrue(item.IsCompleted);
        Assert.AreEqual(0, fixture.Engine.Loads); Assert.AreEqual(0, fixture.Engine.Runs);
        Assert.IsEmpty(fixture.Engine.GpuRequests);
        CollectionAssert.AreEqual(fixture.InputBytes, File.ReadAllBytes(Fixture.Result(item)!));
        Assert.AreEqual(readOnlySource, File.GetAttributes(Fixture.Source(item)).HasFlag(FileAttributes.ReadOnly));
        Assert.IsFalse(File.GetAttributes(Fixture.Result(item)!).HasFlag(FileAttributes.ReadOnly));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OneTimesVideo_OnlyAcquiresInterpolation_AndItsFailureReturnsThePermit(bool useGpu) {
        var reader = new SourceReader { Readable = true };
        var interpolation = new Mock<IInferenceModelProvider<IFrameInterpolator>>(MockBehavior.Strict);
        interpolation.Setup(provider => provider.AcquireAsync(useGpu, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Controlled interpolation model failure"));
        await using var fixture = new Fixture(style: false, video: new(reader, new([])), interpolation: interpolation.Object);
        var item = fixture.Add(useGpu: useGpu, scale: 1, sourceProblem: "video-interpolation");
        await item.Execution.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(TaskStatus.Faulted, Fixture.Status(item));
        Assert.AreEqual("Controlled interpolation model failure", item.FailureReason);
        Assert.IsEmpty(fixture.Engine.GpuRequests); Assert.AreEqual(0, fixture.Engine.Loads);
        interpolation.Verify(provider => provider.AcquireAsync(useGpu, It.IsAny<CancellationToken>()), Times.Once);
        Assert.IsEmpty(Directory.GetDirectories(Constants.CommonPaths.TempDir));
        CollectionAssert.AreEqual(fixture.InputBytes, File.ReadAllBytes(Fixture.Source(item)));
        var next = fixture.Add();
        await next.Execution.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(next.IsCompleted);
    }

    [TestMethod]
    public async Task QualityRestoreAtOriginalSize_StillAcquiresAndRunsTheEnhancementModel() {
        await using var fixture = new Fixture(style: false);
        var item = fixture.Add(scale: 1, qualityRestore: true);
        await item.Execution.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.IsTrue(item.IsCompleted);
        Assert.AreEqual(1, fixture.Engine.Loads); Assert.AreEqual(1, fixture.Engine.Runs);
        using var result = new Bitmap(Fixture.Result(item)!);
        Assert.AreEqual(new Size(2, 2), result.Size);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ZeroStyleStrength_DoesNotLoadEitherModelAndKeepsOriginalBytes(bool readOnlySource) {
        await using var fixture = new Fixture(style: true);
        fixture.Engine.FailureStage = "load";
        var item = fixture.Add(strength: 0, readOnlySource: readOnlySource);
        await item.Execution.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.IsTrue(item.IsCompleted);
        Assert.IsEmpty(fixture.Engine.StyleStrengths);
        Assert.IsEmpty(fixture.Engine.GpuRequests);
        CollectionAssert.AreEqual(fixture.InputBytes, File.ReadAllBytes(Fixture.Result(item)!));
        Assert.AreEqual(readOnlySource, (File.GetAttributes(Fixture.Source(item)) & FileAttributes.ReadOnly) != 0);
        Assert.IsFalse((File.GetAttributes(Fixture.Result(item)!) & FileAttributes.ReadOnly) != 0);
    }

    [TestMethod]
    public async Task InvalidEnhancedOutput_CleansStyleTaskFilesAndAllowsNextTask() {
        await using var fixture = new Fixture(style: true);
        fixture.Engine.CorruptNextEnhancedOutput = true;
        var failed = fixture.Add();
        await failed.Execution.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.AreEqual(TaskStatus.Faulted, Fixture.Status(failed));
        Assert.IsFalse(failed.IsTemporaryResult);
        Assert.IsEmpty(Directory.GetDirectories(Constants.CommonPaths.TempDir), "Invalid model output must be cleaned after finalization fails.");
        CollectionAssert.AreEqual(fixture.InputBytes, File.ReadAllBytes(Fixture.Source(failed)));
        var next = fixture.Add();
        await next.Execution.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.IsTrue(next.IsCompleted, "Finalization failure must return the concurrency permit.");
        using var result = new Bitmap(Fixture.Result(next)!);
        Assert.AreEqual(2, result.Width);
        Assert.AreEqual(2, result.Height);
    }

    [TestMethod]
    public async Task StyleOptions_AlwaysEnhanceAfterTransfer_AndRestoreAlpha() {
        await using var fixture = new Fixture(style: true);
        var item = fixture.Add(strength: 0.4f, preserveColor: true, useGpu: false);
        await item.Execution.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.IsTrue(item.IsCompleted);
        CollectionAssert.AreEqual(new[] { 0.4f }, fixture.Engine.StyleStrengths.ToArray());
        CollectionAssert.AreEqual(new[] { false }, fixture.Engine.GpuRequests.ToArray());
        Assert.AreEqual(1, fixture.Engine.Runs, "Even a small source must pass through enhancement after style transfer.");
        using var result = new Bitmap(Fixture.Result(item)!);
        Assert.AreEqual(2, result.Width); Assert.AreEqual(2, result.Height);
        Assert.AreEqual(0, result.GetPixel(1, 0).A);
    }
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EachTask_ForwardsItsOwnGpuChoice_ToTheEnhancementStage(bool style) {
        await using var fixture = new Fixture(style);
        var cpu = fixture.Add(useGpu: false);
        var gpu = fixture.Add(useGpu: true);
        await Task.WhenAll(cpu.Execution, gpu.Execution).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.IsTrue(cpu.IsCompleted && gpu.IsCompleted);
        CollectionAssert.AreEquivalent(new[] { false, true }, fixture.Engine.GpuRequests.ToArray());
    }

    [TestMethod]
    [DataRow(false, 2)]
    [DataRow(true, 3)]
    public async Task Queue_RespectsConcurrencyLimit_AndPublishesReadableResults(bool style, int limit) {
        await using var fixture = new Fixture(style, hold: true);
        var items = Enumerable.Range(0, limit + 2).Select(_ => fixture.Add()).ToArray();
        await WaitAsync(() => fixture.Engine.Active == limit);
        Assert.IsTrue(items.Skip(limit).All(item => item.IsPending));
        fixture.Engine.Release();
        await Task.WhenAll(items.Select(item => item.Execution)).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.AreEqual(limit, fixture.Engine.MaximumActive);
        Assert.AreEqual(items.Length, fixture.Engine.Runs);
        foreach (var item in items) {
            Assert.IsTrue(item.IsCompleted);
            Assert.IsTrue(item.IsTemporaryResult);
            string path = Fixture.Result(item)!;
            Assert.IsTrue(File.Exists(path));
            using var output = new Bitmap(path);
            Assert.AreEqual(style ? 2 : 4, output.Width);
            Assert.AreEqual(style ? 2 : 4, output.Height);
            CollectionAssert.AreEqual(fixture.InputBytes, File.ReadAllBytes(Fixture.Source(item)));
            if (style) await WaitAsync(() => !File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "styled.png"))
                && !File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "upscaled.png")));
        }
    }

    [TestMethod]
    [DataRow(false, 2)]
    [DataRow(true, 3)]
    public async Task RemovingQueuedTask_DoesNotRunItOrLeakAPermit(bool style, int limit) {
        await using var fixture = new Fixture(style, hold: true);
        var items = Enumerable.Range(0, limit + 1).Select(_ => fixture.Add()).ToArray();
        await WaitAsync(() => fixture.Engine.Active == limit);
        var queued = items[^1];
        fixture.Remove(queued);
        await queued.Execution.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitAsync(() => !fixture.Contains(queued));
        Assert.AreEqual(TaskStatus.Canceled, Fixture.Status(queued));
        Assert.AreEqual(string.Empty, queued.FailureReason);
        Assert.IsNull(fixture.WorkingDirectory(queued), "A canceled queued task must not create a work directory.");
        var next = fixture.Add();
        fixture.Engine.Release();
        await Task.WhenAll(items.Append(next).Select(item => item.Execution)).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.AreEqual(limit + 1, fixture.Engine.Runs);
        Assert.IsTrue(next.IsCompleted);
        Assert.IsLessThanOrEqualTo(limit, fixture.Engine.MaximumActive);
    }

    [TestMethod]
    [DataRow(false, 2)]
    [DataRow(true, 3)]
    public async Task RemovingRunningTask_CleansItsFilesAndLetsQueuedWorkStart(bool style, int limit) {
        await using var fixture = new Fixture(style, hold: true);
        var items = Enumerable.Range(0, limit + 1).Select(_ => fixture.Add()).ToArray();
        await WaitAsync(() => fixture.Engine.Active == limit);
        string directory = fixture.WorkingDirectory(items[0])!;
        Assert.IsTrue(Directory.Exists(directory));
        fixture.Remove(items[0]);
        await items[0].Execution.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitAsync(() => !fixture.Contains(items[0]) && fixture.Engine.Runs == limit + 1);
        Assert.AreEqual(TaskStatus.Canceled, Fixture.Status(items[0]));
        Assert.AreEqual(string.Empty, items[0].FailureReason);
        Assert.IsFalse(Directory.Exists(directory));
        fixture.Engine.Release();
        await Task.WhenAll(items.Select(item => item.Execution)).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.IsTrue(items[^1].IsCompleted);
        Assert.IsLessThanOrEqualTo(limit, fixture.Engine.MaximumActive);
    }

    [TestMethod]
    [DataRow(false, "load")]
    [DataRow(false, "upscale")]
    [DataRow(true, "load")]
    [DataRow(true, "style")]
    [DataRow(true, "upscale")]
    public async Task ModelFailure_CleansPartialFiles_AndNextTaskStillCompletes(bool style, string stage) {
        await using var fixture = new Fixture(style);
        fixture.Engine.FailureStage = stage;
        var failed = fixture.Add();
        await failed.Execution.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(TaskStatus.Faulted, Fixture.Status(failed));
        Assert.AreEqual("Controlled model failure at " + stage, failed.FailureReason);
        Assert.IsFalse(failed.IsTemporaryResult);
        Assert.IsEmpty(Directory.GetDirectories(Constants.CommonPaths.TempDir), "Failed model work must not leave its partial outputs behind.");
        var next = fixture.Add();
        await next.Execution.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(next.IsCompleted, "A failed job must return its concurrency permit.");
        Assert.AreEqual(string.Empty, next.FailureReason, "A later task must not inherit the previous task's failure.");
        Assert.AreEqual("Controlled model failure at " + stage, failed.FailureReason);
        Assert.IsTrue(File.Exists(Fixture.Result(next)));
        CollectionAssert.AreEqual(fixture.InputBytes, File.ReadAllBytes(Fixture.Source(failed)));
    }

    [TestMethod]
    [DataRow(false, 2)]
    [DataRow(true, 3)]
    public async Task Dispose_CancelsRunningAndQueuedWorkAndCleansTemporaryDirectories(bool style, int limit) {
        await using var fixture = new Fixture(style, hold: true);
        var items = Enumerable.Range(0, limit + 2).Select(_ => fixture.Add()).ToArray();
        await WaitAsync(() => fixture.Engine.Active == limit);
        fixture.DisposeViewModels();
        await Task.WhenAll(items.Select(item => item.Execution)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(items.All(item => Fixture.Status(item) == TaskStatus.Canceled));
        Assert.IsEmpty(Directory.GetDirectories(Constants.CommonPaths.TempDir));
        Assert.AreEqual(0, fixture.Engine.Active);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("corrupt-image")]
    [DataRow("image-size")]
    [DataRow("video-common-size")]
    [DataRow("video-size")]
    [DataRow("video-metadata")]
    public async Task InvalidEnhancementSourceOrTarget_DoesNotAcquireModelsAndReturnsThePermit(string problem) {
        var reader = new SourceReader();
        await using var fixture = new Fixture(style: false, video: new(reader, new([])));
        var failed = fixture.Add(sourceProblem: problem);
        await failed.Execution.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(TaskStatus.Faulted, Fixture.Status(failed));
        Assert.IsEmpty(fixture.Engine.GpuRequests); Assert.AreEqual(0, fixture.Engine.Loads); Assert.AreEqual(0, fixture.Engine.Runs);
        Assert.AreEqual(problem == "video-metadata" ? 1 : 0, reader.Reads);
        if (problem == "video-metadata") Assert.AreEqual(reader.Error.Message, failed.FailureReason);
        if (problem is "image-size" or "video-common-size")
            StringAssert.Contains(failed.FailureReason, "The requested output size is invalid or too large.");
        Assert.IsTrue(fixture.WorkingDirectory(failed) == null || !Directory.Exists(fixture.WorkingDirectory(failed)));
        var next = fixture.Add();
        await next.Execution.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(next.IsCompleted, "Source validation failure must return the concurrency permit.");
        Assert.AreEqual(1, fixture.Engine.Loads); Assert.HasCount(1, fixture.Engine.GpuRequests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SourceChangedWhileQueued_IsRevalidatedBeforeAcquiringModel(bool corrupt) {
        await using var fixture = new Fixture(style: false, hold: true);
        var running = new[] { fixture.Add(), fixture.Add() };
        await WaitAsync(() => fixture.Engine.Active == 2);
        var queued = fixture.Add();
        Assert.IsTrue(queued.IsPending);
        if (corrupt) File.WriteAllText(Fixture.Source(queued), "source changed while queued");
        else File.Delete(Fixture.Source(queued));
        fixture.Engine.Release();
        await Task.WhenAll(running.Append(queued).Select(item => item.Execution)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(running.All(item => item.IsCompleted)); Assert.AreEqual(TaskStatus.Faulted, Fixture.Status(queued));
        Assert.HasCount(2, fixture.Engine.GpuRequests); Assert.AreEqual(2, fixture.Engine.Loads); Assert.AreEqual(2, fixture.Engine.Runs);
        Assert.IsNull(fixture.WorkingDirectory(queued));
        var next = fixture.Add(); await next.Execution.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(next.IsCompleted);
    }

    [TestMethod]
    public async Task CancelDuringVideoValidation_DoesNotAcquireEitherModel() {
        var reader = new SourceReader { WaitForCancellation = true };
        await using var fixture = new Fixture(style: false, video: new(reader, new([])));
        var item = fixture.Add(sourceProblem: "video-metadata");
        await reader.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(TaskStatus.Running, Fixture.Status(item));
        Assert.IsEmpty(fixture.Engine.GpuRequests);
        fixture.Remove(item);
        await item.Execution.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(TaskStatus.Canceled, Fixture.Status(item)); Assert.AreEqual(0, fixture.Engine.Loads);
        Assert.IsEmpty(fixture.Engine.GpuRequests); Assert.AreEqual(0, fixture.Engine.Runs);
        Assert.IsFalse(Directory.Exists(fixture.WorkingDirectory(item)));
    }

    private sealed class SourceReader : IVideoReader {
        public bool Readable { get; init; }
        public bool WaitForCancellation { get; init; }
        public int Reads { get; private set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public InvalidDataException Error { get; } = new("Controlled source metadata failure");
        public async Task<VideoResolutionInfo> ReadInfoAsync(string path, string? previewPath = null, CancellationToken token = default,
            bool countPackets = false, bool countDecodedFrames = false) {
            Reads++; Assert.IsNull(previewPath, "Source validation must not create comparison PNG sidecars.");
            Started.TrySetResult();
            if (WaitForCancellation) await Task.Delay(Timeout.Infinite, token);
            if (Readable) return new(2, 2, 30, 2, TimeSpan.FromSeconds(2d / 30), false);
            throw Error;
        }
        public Task<byte[]> ReadThumbnailAsync(string path, int maxDimension = 192, CancellationToken token = default) => throw new NotSupportedException();
        public IVideoFrameReader OpenFrames(string path, VideoResolutionInfo info, bool includeTimings = false) => Readable ? new FirstFrame() : throw new NotSupportedException();
        private sealed class FirstFrame : IVideoFrameReader {
            public VideoFrameTiming Timing => new(0, 1 / 30d);
            public bool Read(OpenCvSharp.Mat destination, CancellationToken token = default) {
                token.ThrowIfCancellationRequested();
                using var frame = new OpenCvSharp.Mat(2, 2, OpenCvSharp.MatType.CV_8UC3, OpenCvSharp.Scalar.Black);
                frame.CopyTo(destination); return true;
            }
            public void Dispose() { }
        }
    }

    private static async Task WaitAsync(Func<bool> condition) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private sealed class Fixture : IAsyncDisposable {
        private readonly bool _style;
        private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "VirtualPaper.TaskTests-" + Guid.NewGuid().ToString("N"))).FullName;
        private readonly string _oldRoot = Constants.CommonPaths.TestRootDir;
        private readonly bool _oldMode = Constants.IsTestMode;
        private readonly IServiceProvider? _previous = PreviousServices();
        private readonly ServiceProvider _services;
        private readonly StyleTranferViewModel _styles;
        private readonly SuperResolutionViewModel _super;
        private readonly List<IntelligentTaskItem> _items = [];
        private int _next;
        public Engine Engine { get; }
        public byte[] InputBytes { get; }

        public Fixture(bool style, bool hold = false, VideoEnhancementPipeline? video = null,
            IInferenceModelProvider<IFrameInterpolator>? interpolation = null) {
            _style = style;
            Constants.IsTestMode = true;
            Constants.CommonPaths.TestRootDir = Path.Combine(_root, "profile");
            string input = Path.Combine(_root, "source.png");
            using (var bitmap = new Bitmap(2, 2)) {
                bitmap.SetPixel(0, 0, Color.Red); bitmap.SetPixel(1, 1, Color.Blue);
                bitmap.Save(input, ImageFormat.Png);
            }
            InputBytes = File.ReadAllBytes(input);
            Engine = new Engine(hold);
            _services = new ServiceCollection()
                .AddSingleton(video ?? new VideoEnhancementPipeline())
                .AddSingleton<IMediaEnhancementService, MediaEnhancementService>()
                .AddSingleton<SuperResolutionViewModel>()
                .AddSingleton<StyleTranferViewModel>()
                .AddSingleton<IStyleTransfer>(Engine)
                .AddSingleton<IInferenceModelProvider<ISuperResolutionModel>>(Engine)
                .AddSingleton<IInferenceModelProvider<IFrameInterpolator>>(interpolation ?? new UnusedInterpolatorProvider())
                .BuildServiceProvider();
            AppServiceLocator.Services = _services;
            _styles = _services.GetRequiredService<StyleTranferViewModel>();
            _super = _services.GetRequiredService<SuperResolutionViewModel>();
        }

        public IntelligentTaskItem Add(bool useGpu = true, float strength = 1, bool preserveColor = false, bool readOnlySource = false, string? sourceProblem = null,
            int scale = 2, bool qualityRestore = false) {
            string extension = sourceProblem?.StartsWith("video-", StringComparison.Ordinal) == true ? ".mp4" : ".png";
            string path = Path.Combine(_root, $"source-{_next++}{extension}");
            File.WriteAllBytes(path, InputBytes);
            if (sourceProblem == "corrupt-image") File.WriteAllText(path, "invalid image");
            if (sourceProblem == "missing") File.Delete(path);
            uint targetWidth = sourceProblem is "image-size" or "video-common-size" ? 32769u : sourceProblem == "video-size" ? 8192u : (uint)(2 * scale);
            uint targetHeight = sourceProblem == "video-size" ? 8192u : (uint)(2 * scale);
            if (readOnlySource) File.SetAttributes(path, FileAttributes.ReadOnly);
            bool added = _style
                ? _styles.AddTask(new StyleTransferData(path, "100 B", ".png", 2, 2, path, "Test", "100 B", ".png", useGpu: useGpu,
                    strength: strength, preserveColor: preserveColor))
                : _super.AddTask(new SuperResolutionData(path, "100 B", extension, 2, 2, qualityRestore ? EnhanceMode.QualityRestore : EnhanceMode.SuperResolution, scale, targetWidth, targetHeight, useGpu,
                    sourceFrameRate: sourceProblem == "video-interpolation" ? 30 : null,
                    outputFrameRate: sourceProblem == "video-interpolation" ? 60 : null,
                    useFrameInterpolation: sourceProblem is "video-metadata" or "video-interpolation"));
            Assert.IsTrue(added);
            IntelligentTaskItem item = _style ? _styles.Tasks[^1] : _super.Tasks[^1];
            _items.Add(item); return item;
        }
        public bool Contains(IntelligentTaskItem item) => _style ? _styles.Tasks.Contains((StyleTransferTaskItem)item) : _super.Tasks.Contains((SuperResolutionTaskItem)item);
        public void Remove(IntelligentTaskItem item) {
            if (item is StyleTransferTaskItem s) s.RemoveCommand!.Execute(null);
            else ((SuperResolutionTaskItem)item).RemoveCommand!.Execute(null);
        }
        public void DisposeViewModels() { _styles.Dispose(); _super.Dispose(); }
        public string? WorkingDirectory(IntelligentTaskItem item) => item is StyleTransferTaskItem s
            ? Engine.Directories.GetValueOrDefault(s.Data.SourceFilePath) : ((SuperResolutionTaskItem)item).WorkingDirectory;
        public static string Source(IntelligentTaskItem item) => item is StyleTransferTaskItem s ? s.Data.SourceFilePath : ((SuperResolutionTaskItem)item).Data.SourceFilePath;
        public static string? Result(IntelligentTaskItem item) => item is StyleTransferTaskItem s ? s.Data.ResultFilePath : ((SuperResolutionTaskItem)item).Data.ResultFilePath;
        public static TaskStatus Status(IntelligentTaskItem item) => item is StyleTransferTaskItem s ? s.Status : ((SuperResolutionTaskItem)item).Status;

        public async ValueTask DisposeAsync() {
            Engine.Release(); DisposeViewModels();
            try { await Task.WhenAll(_items.Select(item => item.Execution)).WaitAsync(TimeSpan.FromSeconds(5)); }
            finally {
                _services.Dispose(); Engine.Dispose();
                AppServiceLocator.Services = _previous!;
                Constants.CommonPaths.TestRootDir = _oldRoot; Constants.IsTestMode = _oldMode;
                foreach (var item in _items) if (File.Exists(Source(item))) File.SetAttributes(Source(item), FileAttributes.Normal);
                Directory.Delete(_root, recursive: true);
            }
        }

        private static IServiceProvider? PreviousServices() {
            try { return AppServiceLocator.Services; }
            catch (InvalidOperationException) { return null; }
        }
    }

    private sealed class UnusedInterpolatorProvider : IInferenceModelProvider<IFrameInterpolator> {
        public Task<InferenceModelLease<IFrameInterpolator>> AcquireAsync(bool useGpu, CancellationToken token = default) =>
            throw new AssertFailedException("Invalid input must not acquire interpolation.");
    }

    private sealed class Engine(bool hold) : IStyleTransfer, ISuperResolutionModel, IInferenceModelProvider<ISuperResolutionModel> {
        public ConcurrentQueue<bool> GpuRequests { get; } = new();
        public ConcurrentQueue<float> StyleStrengths { get; } = new();
        public Task<InferenceModelLease<ISuperResolutionModel>> AcquireAsync(bool useGpu, CancellationToken token = default) {
            token.ThrowIfCancellationRequested();
            GpuRequests.Enqueue(useGpu);
            return Task.FromResult(new InferenceModelLease<ISuperResolutionModel>(this, () => { }));
        }
        private readonly ManualResetEventSlim _release = new(!hold);
        private int _active, _maximum, _runs, _failed, _loads;
        private bool _disposed;
        public string ModelPath => "controlled-test-model";
        public int Active => Volatile.Read(ref _active);
        public int MaximumActive => Volatile.Read(ref _maximum);
        public int Runs => Volatile.Read(ref _runs);
        public int Loads => Volatile.Read(ref _loads);
        public string? FailureStage { get; set; }
        public bool CorruptNextEnhancedOutput { get; set; }
        public ConcurrentDictionary<string, string> Directories { get; } = new(StringComparer.OrdinalIgnoreCase);
        public void Release() => _release.Set();
        public void LoadModel(string? path = null) { Interlocked.Increment(ref _loads); FailIfRequested("load", null); }
        public string RunAndSave(string input, string style, string output, float alpha = 1, int contentSize = 512, int styleSize = 512, CancellationToken ct = default) {
            StyleStrengths.Enqueue(alpha);
            Directories[input] = Path.GetDirectoryName(output)!;
            FailIfRequested("style", output);
            ct.ThrowIfCancellationRequested(); File.Copy(input, output, true); return output;
        }
        public OpenCvSharp.Mat Run(OpenCvSharp.Mat input, uint width, uint height, CancellationToken ct = default) {
            int active = Interlocked.Increment(ref _active);
            int previous;
            do { previous = _maximum; if (previous >= active) break; }
            while (Interlocked.CompareExchange(ref _maximum, active, previous) != previous);
            Interlocked.Increment(ref _runs);
            try {
                FailIfRequested("upscale", null);
                _release.Wait(ct); ct.ThrowIfCancellationRequested();
                if (CorruptNextEnhancedOutput) {
                    CorruptNextEnhancedOutput = false;
                    return new OpenCvSharp.Mat();
                }
                var result = new OpenCvSharp.Mat();
                OpenCvSharp.Cv2.Resize(input, result, new OpenCvSharp.Size(width, height)); return result;
            }
            finally { Interlocked.Decrement(ref _active); }
        }
        private void FailIfRequested(string stage, string? output) {
            if (FailureStage == stage && Interlocked.Exchange(ref _failed, 1) == 0) {
                if (output != null) File.WriteAllText(output, "partial model output");
                throw new IOException("Controlled model failure at " + stage);
            }
        }
        public void Dispose() { if (_disposed) return; _disposed = true; _release.Dispose(); }
    }
}
