using Moq;
using VirtualPaper.WpSettingsPanel.Utils.Interfaces;
using VirtualPaper.WpSettingsPanel.ViewModels;

namespace VirtualPaper.UI.Test.T_WpSettings;

[TestClass]
public class LockScreenViewModelTests {
    [TestInitialize]
    public void Initialize() {
        _platform = new Mock<ILockScreenService>(MockBehavior.Strict);
        _model = new LockScreenViewModel(_platform.Object);
        _folder = Path.Combine(Path.GetTempPath(), "VirtualPaper-LockScreen-Test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        _image = Path.Combine(_folder, "image.png");
        File.WriteAllBytes(_image, [1, 2, 3]);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_folder, recursive: true);

    [TestMethod]
    public async Task ReadCurrent_ReturnsOwnedBytes_AndDisposesTheSource() {
        var source = new PreviewStream([1, 2, 3]);
        _platform.Setup(item => item.OpenCurrentImageAsync(It.IsAny<CancellationToken>())).ReturnsAsync(source);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, await _model.ReadCurrentAsync());
        Assert.IsTrue(source.Disposed);
        Assert.IsFalse(_model.IsBusy);
        Assert.AreEqual(string.Empty, _model.MessageKey);
        _platform.Verify(item => item.OpenCurrentImageAsync(It.IsAny<CancellationToken>()), Times.Once);
        _platform.VerifyNoOtherCalls();
    }

    [TestMethod]
    [DataRow(".mp4")]
    [DataRow(".webp")]
    [DataRow(".html")]
    public async Task UnsupportedFiles_DoNotReachTheSystemSetter(string extension) {
        string path = Path.Combine(_folder, "unsupported" + extension);
        File.WriteAllBytes(path, [1]);
        Assert.IsFalse(await _model.ApplyAsync(path));
        Assert.AreEqual("LockScreen_ApplyFailed", _model.MessageKey);
        _platform.VerifyNoOtherCalls();
    }

    [TestMethod]
    [DataRow("empty")]
    [DataRow("denied")]
    [DataRow("read")]
    [DataRow("oversize")]
    [DataRow("null")]
    public async Task UnavailablePreview_IsInformational_AndReleasesResources(string reason) {
        var source = new PreviewStream(reason == "empty" ? [] : [1],
            oversized: reason == "oversize", failRead: reason == "read");
        var open = _platform.Setup(item => item.OpenCurrentImageAsync(It.IsAny<CancellationToken>()));
        if (reason == "denied") open.ThrowsAsync(new UnauthorizedAccessException("System image is protected."));
        else open.ReturnsAsync(reason == "null" ? null! : source);
        Assert.IsNull(await _model.ReadCurrentAsync());
        Assert.AreEqual(string.Empty, _model.MessageKey);
        Assert.IsFalse(_model.IsError);
        Assert.IsFalse(_model.IsBusy);
        if (reason is not ("denied" or "null")) Assert.IsTrue(source.Disposed);
        if (reason == "oversize") Assert.AreEqual(0, source.ReadCalls, "Oversized seekable images must be rejected before allocating a copy.");
    }

    [TestMethod]
    public async Task CancelledOpening_DisposesALateStream_WithoutReportingAnError() {
        using var cancellation = new CancellationTokenSource();
        var opened = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        _platform.Setup(item => item.OpenCurrentImageAsync(cancellation.Token)).Returns(opened.Task);
        var pending = _model.ReadCurrentAsync(cancellation.Token);
        cancellation.Cancel();
        var source = new PreviewStream([1, 2]);
        opened.SetResult(source);
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        Assert.IsTrue(source.Disposed);
        Assert.IsFalse(_model.IsBusy);
        Assert.AreEqual(string.Empty, _model.MessageKey);
    }

    [TestMethod]
    public async Task NonSeekablePreview_StopsAtTheSameMemoryBound() {
        using var source = new UnboundedPreviewStream();
        _platform.Setup(item => item.OpenCurrentImageAsync(It.IsAny<CancellationToken>())).ReturnsAsync(source);
        Assert.IsNull(await _model.ReadCurrentAsync());
        Assert.IsTrue(source.Disposed);
        Assert.IsGreaterThan((long)LockScreenViewModel.MaxPreviewBytes, source.BytesRead);
        Assert.IsLessThanOrEqualTo((long)LockScreenViewModel.MaxPreviewBytes + 64 * 1024, source.BytesRead);
        Assert.AreEqual(string.Empty, _model.MessageKey);
    }

    [TestMethod]
    public async Task RefreshAfterFailure_RecoversWithoutAnActionNotice() {
        var source = new PreviewStream([7, 8]);
        _platform.SetupSequence(item => item.OpenCurrentImageAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Unavailable"))
            .ReturnsAsync(source);
        Assert.IsNull(await _model.ReadCurrentAsync());
        CollectionAssert.AreEqual(new byte[] { 7, 8 }, await _model.ReadCurrentAsync());
        Assert.AreEqual(string.Empty, _model.MessageKey);
        Assert.IsTrue(source.Disposed);
    }

    [TestMethod]
    public async Task OriginalSourceBecomesUnavailable_DoesNotReuseThePreviousPreview() {
        var source = new PreviewStream([7, 8]);
        _platform.SetupSequence(item => item.OpenCurrentImageAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(source)
            .ThrowsAsync(new InvalidDataException("Windows did not provide an original image."));
        CollectionAssert.AreEqual(new byte[] { 7, 8 }, await _model.ReadCurrentAsync());
        Assert.IsNull(await _model.ReadCurrentAsync());
        Assert.AreEqual(string.Empty, _model.MessageKey);
        Assert.IsFalse(_model.IsError);
        Assert.IsFalse(_model.IsBusy);
        Assert.IsTrue(source.Disposed);
        _platform.Verify(item => item.OpenCurrentImageAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
        _platform.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task Apply_UsesTheExistingSettingOperation_AndReportsActualSuccess() {
        _platform.Setup(item => item.SetImageAsync(_image, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        Assert.IsTrue(await _model.ApplyAsync(_image));
        Assert.AreEqual("InfobarMsg_Success", _model.MessageKey);
        Assert.IsFalse(_model.IsError);
        Assert.IsFalse(_model.IsBusy);
        _platform.Verify(item => item.SetImageAsync(_image, It.IsAny<CancellationToken>()), Times.Once);
        _platform.VerifyNoOtherCalls();
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    public async Task PreviewRefresh_PreservesTheLastActionResult(bool applied, bool previewAvailable) {
        var setting = _platform.Setup(item => item.SetImageAsync(_image, It.IsAny<CancellationToken>()));
        if (applied) setting.Returns(Task.CompletedTask);
        else setting.ThrowsAsync(new UnauthorizedAccessException("Policy denied."));
        var source = new PreviewStream([7, 8]);
        var preview = _platform.Setup(item => item.OpenCurrentImageAsync(It.IsAny<CancellationToken>()));
        if (previewAvailable) preview.ReturnsAsync(source);
        else preview.ThrowsAsync(new InvalidDataException("No confirmed image source."));

        Assert.AreEqual(applied, await _model.ApplyAsync(_image));
        var bytes = await _model.ReadCurrentAsync();
        if (previewAvailable) {
            CollectionAssert.AreEqual(new byte[] { 7, 8 }, bytes);
            Assert.IsTrue(source.Disposed);
        }
        else Assert.IsNull(bytes);
        Assert.AreEqual(applied ? "InfobarMsg_Success" : "LockScreen_ApplyFailed", _model.MessageKey);
        Assert.AreEqual(!applied, _model.IsError);
        Assert.IsFalse(_model.IsBusy);
        _platform.Verify(item => item.SetImageAsync(_image, It.IsAny<CancellationToken>()), Times.Once);
        _platform.Verify(item => item.OpenCurrentImageAsync(It.IsAny<CancellationToken>()), Times.Once);
        _platform.VerifyNoOtherCalls();
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("missing.png")]
    public async Task MissingSelection_NeverCallsTheSystem(string path) {
        Assert.IsFalse(await _model.ApplyAsync(path.Length == 0 ? path : Path.Combine(_folder, path)));
        Assert.AreEqual("LockScreen_ApplyFailed", _model.MessageKey);
        Assert.IsTrue(_model.IsError);
        _platform.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task CancellationBeforeApply_DoesNotChangeTheSystem() {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _model.ApplyAsync(_image, cancellation.Token));
        Assert.IsFalse(_model.IsBusy);
        Assert.AreEqual(string.Empty, _model.MessageKey);
        _platform.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task SettingFailure_DoesNotReportSuccess() {
        _platform.Setup(item => item.SetImageAsync(_image, It.IsAny<CancellationToken>())).ThrowsAsync(new UnauthorizedAccessException("Policy denied."));
        Assert.IsFalse(await _model.ApplyAsync(_image));
        Assert.AreEqual("LockScreen_ApplyFailed", _model.MessageKey);
        Assert.IsTrue(_model.IsError);
        Assert.IsFalse(_model.IsBusy);
    }

    [TestMethod]
    public async Task PendingApply_RejectsConcurrentActions_AndKeepsACommittedResultAfterCancellation() {
        using var cancellation = new CancellationTokenSource();
        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var issued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _platform.Setup(item => item.SetImageAsync(_image, cancellation.Token)).Returns(() => {
            issued.TrySetResult();
            return applied.Task;
        });
        var first = _model.ApplyAsync(_image, cancellation.Token);
        try {
            await issued.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(_model.IsBusy);
            Assert.IsFalse(await _model.ApplyAsync(_image));
            Assert.IsNull(await _model.ReadCurrentAsync());
            Assert.IsFalse(await _model.OpenWindowsSettingsAsync());
            cancellation.Cancel();
        }
        finally { applied.TrySetResult(); }
        Assert.IsTrue(await first, "A completed system change must not be reported as cancelled afterwards.");
        Assert.AreEqual("InfobarMsg_Success", _model.MessageKey);
        _platform.Verify(item => item.SetImageAsync(_image, cancellation.Token), Times.Once);
        _platform.VerifyNoOtherCalls();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task OpeningSettings_IsNavigation_AndNeverClaimsToRestoreTheMode(bool opened) {
        _platform.Setup(item => item.OpenWindowsSettingsAsync()).ReturnsAsync(opened);
        Assert.AreEqual(opened, await _model.OpenWindowsSettingsAsync());
        Assert.AreEqual(opened ? string.Empty : "LockScreen_SettingsFailed", _model.MessageKey);
        Assert.AreEqual(!opened, _model.IsError);
        Assert.IsFalse(_model.IsBusy);
        _platform.Verify(item => item.OpenWindowsSettingsAsync(), Times.Once);
        _platform.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task SettingsLaunchFailure_LeavesThePageUsable() {
        _platform.Setup(item => item.OpenWindowsSettingsAsync()).ThrowsAsync(new IOException("No handler."));
        Assert.IsFalse(await _model.OpenWindowsSettingsAsync());
        Assert.IsTrue(_model.IsError);
        Assert.AreEqual("LockScreen_SettingsFailed", _model.MessageKey);
        Assert.IsFalse(_model.IsBusy);
    }

    [TestMethod]
    [DataRow(3840u, 2160u, 1200, 675)]
    [DataRow(2160u, 3840u, 382, 680)]
    [DataRow(200000u, 100u, 1200, 1)]
    [DataRow(100u, 200000u, 1, 680)]
    [DataRow(320u, 200u, 320, 200)]
    [DataRow(uint.MaxValue, uint.MaxValue, 680, 680)]
    public void PreviewDecode_IsBoundedForLandscapePortraitAndExtremeImages(uint width, uint height, int expectedWidth, int expectedHeight) {
        Assert.AreEqual((expectedWidth, expectedHeight), LockScreenViewModel.GetPreviewDecodeSize(width, height));
    }

    [TestMethod]
    [DataRow(0u, 1080u)]
    [DataRow(1920u, 0u)]
    public void EmptyPreviewDimensions_AreRejected(uint width, uint height) {
        Assert.Throws<InvalidDataException>(() => LockScreenViewModel.GetPreviewDecodeSize(width, height));
    }

    private sealed class PreviewStream(byte[] data, bool oversized = false, bool failRead = false) : MemoryStream(data) {
        public bool Disposed { get; private set; }
        public int ReadCalls { get; private set; }
        public override long Length => oversized ? LockScreenViewModel.MaxPreviewBytes + 1L : base.Length;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) {
            ReadCalls++;
            return failRead ? ValueTask.FromException<int>(new IOException("Read failed.")) : base.ReadAsync(buffer, token);
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }

    private sealed class UnboundedPreviewStream : Stream {
        public long BytesRead { get; private set; }
        public bool Disposed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) {
            token.ThrowIfCancellationRequested();
            buffer.Span.Clear(); BytesRead += buffer.Length;
            return ValueTask.FromResult(buffer.Length);
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }

    private Mock<ILockScreenService> _platform = null!;
    private LockScreenViewModel _model = null!;
    private string _folder = null!;
    private string _image = null!;
}
