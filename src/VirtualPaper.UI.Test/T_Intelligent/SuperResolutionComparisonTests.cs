using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.IntelligentPanel.Services;
using VirtualPaper.IntelligentPanel.ViewModels;

namespace VirtualPaper.UI.Test.T_Intelligent;

[TestClass]
[DoNotParallelize]
public class SuperResolutionComparisonTests {
    private string _root = null!;
    private IServiceProvider? _previous;
    private ServiceProvider _services = null!;
    private SuperResolutionViewModel _viewModel = null!;
    private Mock<IIntelligentTaskDialogs> _dialogs = null!;

    [TestInitialize]
    public void Setup() {
        _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-comparison-" + Guid.NewGuid().ToString("N"))).FullName;
        try { _previous = AppServiceLocator.Services; } catch (InvalidOperationException) { }
        _dialogs = new(MockBehavior.Strict);
        _services = new ServiceCollection().AddSingleton(_dialogs.Object).BuildServiceProvider();
        AppServiceLocator.Services = _services;
        _viewModel = new();
    }

    [TestCleanup]
    public void Cleanup() {
        _viewModel.Dispose(); _services.Dispose();
        AppServiceLocator.Services = _previous!;
        Directory.Delete(_root, recursive: true);
    }

    [TestMethod]
    [DataRow(".png")]
    [DataRow(".mp4")]
    public async Task Preview_UsesBothPreviewPathsWithoutChangingResult(string extension) {
        var task = CreateTask(extension); using var lifetime = task.Cts;
        _dialogs.Setup(service => service.ShowComparisonAsync(task)).ReturnsAsync(false);
        string? result = task.ResultFilePath;
        await _viewModel.PreviewResultAsync(task);
        _dialogs.Verify(service => service.ShowComparisonAsync(task), Times.Once);
        Assert.AreEqual(result, task.ResultFilePath);
        Assert.IsTrue(File.Exists(task.SourcePreviewPath)); Assert.IsTrue(File.Exists(task.ResultPreviewPath));
    }

    [TestMethod]
    public async Task ConcurrentPreviewRequests_ShareOneDialogAndCanReopenAfterClose() {
        var task = CreateTask(".png"); using var lifetime = task.Cts;
        var close = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogs.Setup(service => service.ShowComparisonAsync(task)).Returns(close.Task);
        var first = _viewModel.PreviewResultAsync(task);
        try {
            await _viewModel.PreviewResultAsync(task).WaitAsync(TimeSpan.FromSeconds(3));
            _dialogs.Verify(service => service.ShowComparisonAsync(task), Times.Once);
        }
        finally { close.TrySetResult(false); await first.WaitAsync(TimeSpan.FromSeconds(3)); }
        await _viewModel.PreviewResultAsync(task);
        _dialogs.Verify(service => service.ShowComparisonAsync(task), Times.Exactly(2));
    }

    [TestMethod]
    public async Task FailedPreview_DoesNotKeepTheDialogGuardLocked() {
        var task = CreateTask(".png"); using var lifetime = task.Cts;
        _dialogs.SetupSequence(service => service.ShowComparisonAsync(task))
            .ThrowsAsync(new IOException("Controlled preview failure.")).ReturnsAsync(false);
        await _viewModel.PreviewResultAsync(task);
        await _viewModel.PreviewResultAsync(task);
        _dialogs.Verify(service => service.ShowComparisonAsync(task), Times.Exactly(2));
    }

    private SuperResolutionTaskItem CreateTask(string extension) {
        string Write(string name) { string path = Path.Combine(_root, name); File.WriteAllText(path, "fixture"); return path; }
        var data = new SuperResolutionData(Write("source" + extension), "fixture", extension, 8, 8,
            EnhanceMode.SuperResolution, 2, 16, 16, false);
        data.SetResult(Write("result" + extension));
        data.SetPreviews(Write("source-preview.png"), Write("result-preview.png"));
        return new(data) { Status = TaskStatus.RanToCompletion };
    }
}
