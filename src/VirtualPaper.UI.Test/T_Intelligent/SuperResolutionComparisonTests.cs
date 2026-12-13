using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.IntelligentPanel.Services;
using VirtualPaper.IntelligentPanel.ViewModels;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.UIComponent.Utils.PanelBus.WpSettingsArgs;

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
        _viewModel = new(Mock.Of<IMediaEnhancementService>());
    }

    [TestCleanup]
    public void Cleanup() {
        PanelMessageCenter.UnregisterAction(PanelContracts.WpSettings.Id, PanelContracts.WpSettings.Action_PreviewFile);
        _viewModel.Dispose(); _services.Dispose();
        AppServiceLocator.Services = _previous!;
        Directory.Delete(_root, recursive: true);
    }

    [TestMethod]
    [DataRow(".png")]
    [DataRow(".mp4")]
    [DataRow(".mkv")]
    public async Task Compare_UsesOriginalMediaWithoutSidecarsOrChangingResult(string extension) {
        var task = CreateTask(extension); using var lifetime = task.Cts;
        _dialogs.Setup(service => service.ShowComparisonAsync(task)).ReturnsAsync(false);
        string? result = task.ResultFilePath;
        await _viewModel.CompareResultAsync(task);
        _dialogs.Verify(service => service.ShowComparisonAsync(task), Times.Once);
        Assert.AreEqual(result, task.ResultFilePath);
        Assert.IsTrue(File.Exists(task.SourceFilePath)); Assert.IsTrue(File.Exists(task.ResultFilePath));
        Assert.HasCount(2, Directory.GetFiles(_root));
    }

    [TestMethod]
    public async Task ConcurrentCompareRequests_ShareOneDialogAndCanReopenAfterClose() {
        var task = CreateTask(".png"); using var lifetime = task.Cts;
        var close = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogs.Setup(service => service.ShowComparisonAsync(task)).Returns(close.Task);
        var first = _viewModel.CompareResultAsync(task);
        try {
            await _viewModel.CompareResultAsync(task).WaitAsync(TimeSpan.FromSeconds(3));
            _dialogs.Verify(service => service.ShowComparisonAsync(task), Times.Once);
        }
        finally { close.TrySetResult(false); await first.WaitAsync(TimeSpan.FromSeconds(3)); }
        await _viewModel.CompareResultAsync(task);
        _dialogs.Verify(service => service.ShowComparisonAsync(task), Times.Exactly(2));
    }

    [TestMethod]
    public async Task FailedCompare_DoesNotKeepTheDialogGuardLocked() {
        var task = CreateTask(".png"); using var lifetime = task.Cts;
        _dialogs.SetupSequence(service => service.ShowComparisonAsync(task))
            .ThrowsAsync(new IOException("Controlled preview failure.")).ReturnsAsync(false);
        await _viewModel.CompareResultAsync(task);
        await _viewModel.CompareResultAsync(task);
        _dialogs.Verify(service => service.ShowComparisonAsync(task), Times.Exactly(2));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task MissingMedia_DoesNotOpenComparison(bool source) {
        var task = CreateTask(".mp4"); using var lifetime = task.Cts;
        File.Delete(source ? task.SourceFilePath! : task.ResultFilePath!);
        await _viewModel.CompareResultAsync(task);
        _dialogs.Verify(service => service.ShowComparisonAsync(It.IsAny<SuperResolutionTaskItem>()), Times.Never);
    }

    [TestMethod]
    [DataRow(".png")]
    [DataRow(".mp4")]
    public async Task Preview_OpensOnlyResultThroughNormalPreview_EvenWhenSourceWasRemoved(string extension) {
        var task = CreateTask(extension); using var lifetime = task.Cts;
        File.Delete(task.SourceFilePath);
        PreviewFileArgs? received = null;
        PanelMessageCenter.RegisterAction<PreviewFileArgs, bool>(PanelContracts.WpSettings.Id,
            PanelContracts.WpSettings.Action_PreviewFile, args => { received = args; return Task.FromResult(true); });

        await _viewModel.PreviewResultAsync(task);

        Assert.IsNotNull(received);
        Assert.AreEqual(task.ResultFilePath, received.FilePath);
        _dialogs.Verify(service => service.ShowComparisonAsync(It.IsAny<SuperResolutionTaskItem>()), Times.Never);
    }

    [TestMethod]
    public async Task Compare_PlayResultChoiceUsesNormalResultPreview() {
        var task = CreateTask(".mp4"); using var lifetime = task.Cts;
        _dialogs.Setup(service => service.ShowComparisonAsync(task)).ReturnsAsync(true);
        string? previewed = null;
        PanelMessageCenter.RegisterAction<PreviewFileArgs, bool>(PanelContracts.WpSettings.Id,
            PanelContracts.WpSettings.Action_PreviewFile, args => { previewed = args.FilePath; return Task.FromResult(true); });

        await _viewModel.CompareResultAsync(task);

        Assert.AreEqual(task.ResultFilePath, previewed);
        _dialogs.Verify(service => service.ShowComparisonAsync(task), Times.Once);
    }

    [TestMethod]
    [DataRow("missing-result")]
    [DataRow("running")]
    [DataRow("disposed")]
    public async Task UnavailableResultOrViewModel_DoesNotOpenPreviewOrCompare(string condition) {
        var task = CreateTask(".png"); using var lifetime = task.Cts;
        if (condition == "missing-result") File.Delete(task.ResultFilePath!);
        else if (condition == "running") task.Status = TaskStatus.Running;
        else _viewModel.Dispose();
        int opened = 0;
        PanelMessageCenter.RegisterAction<PreviewFileArgs, bool>(PanelContracts.WpSettings.Id,
            PanelContracts.WpSettings.Action_PreviewFile, _ => { opened++; return Task.FromResult(true); });

        await _viewModel.PreviewResultAsync(task);
        await _viewModel.CompareResultAsync(task);

        Assert.AreEqual(0, opened);
        _dialogs.Verify(service => service.ShowComparisonAsync(It.IsAny<SuperResolutionTaskItem>()), Times.Never);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Preview_DoesNotReenterAndCanRetryAfterCompletionOrFailure(bool fail) {
        var task = CreateTask(".png"); using var lifetime = task.Cts;
        var close = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int opened = 0;
        PanelMessageCenter.RegisterAction<PreviewFileArgs, bool>(PanelContracts.WpSettings.Id,
            PanelContracts.WpSettings.Action_PreviewFile, _ => { opened++; return opened == 1 ? close.Task : Task.FromResult(true); });
        var first = _viewModel.PreviewResultAsync(task);
        try {
            Assert.IsTrue(task.IsOpeningPreview);
            Assert.AreEqual(0d, task.PreviewTextOpacity);
            await _viewModel.PreviewResultAsync(task).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.AreEqual(1, opened);
        }
        finally {
            if (fail) close.TrySetException(new IOException("Controlled preview failure."));
            else close.TrySetResult(true);
            await first.WaitAsync(TimeSpan.FromSeconds(3));
        }
        Assert.IsFalse(task.IsOpeningPreview);
        Assert.AreEqual(1d, task.PreviewTextOpacity);
        await _viewModel.PreviewResultAsync(task);
        Assert.AreEqual(2, opened);
        _dialogs.Verify(service => service.ShowComparisonAsync(It.IsAny<SuperResolutionTaskItem>()), Times.Never);
    }

    private SuperResolutionTaskItem CreateTask(string extension) {
        string Write(string name) { string path = Path.Combine(_root, name); File.WriteAllText(path, "fixture"); return path; }
        var data = new SuperResolutionData(Write("source" + extension), "fixture", extension, 8, 8,
            EnhanceMode.SuperResolution, 2, 16, 16, false);
        data.SetResult(Write("result" + extension));
        return new(data) { Status = TaskStatus.RanToCompletion };
    }
}
