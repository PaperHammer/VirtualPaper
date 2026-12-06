using System.Globalization;
using System.Reflection;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils;
using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.IntelligentPanel.ViewModels;
using VirtualPaper.UIComponent.Utils;
using WinUI3Localizer;

namespace VirtualPaper.UI.Test.T_Intelligent;

[TestClass]
[DoNotParallelize]
public class TaskParameterPresentationTests {
    private ILocalizer? _previous;
    private CultureInfo _previousCulture = null!;
    private readonly Dictionary<string, string> _strings = new() {
        [Constants.I18n.Intelligent_Style_TaskParameters] = "Strength={0}; Colors={1}; GPU={2}",
        [Constants.I18n.Intelligent_Enhance_TaskParameters] = "Output={0}×{1}; GPU={2}",
        [Constants.I18n.Intelligent_Enhance_TaskFrameRates] = "FPS: {0:0.###} → {1:0.###}",
        [Constants.I18n.Intelligent_Enhance_Interpolation] = "AI interpolation",
        [Constants.I18n.Intelligent_Task_TimeEstimating] = "Estimating; elapsed={0}",
        [Constants.I18n.Intelligent_Task_TimeRemaining] = "Remaining={0}; elapsed={1}",
        [Constants.I18n.Intelligent_Task_ElapsedTime] = "Elapsed={0}",
        [Constants.I18n.Intelligent_Task_DurationSeconds] = "{0}s",
        [Constants.I18n.Intelligent_Task_DurationMinutes] = "{0}m {1}s",
        [Constants.I18n.Intelligent_Task_DurationHours] = "{0}h {1}m {2}s",
        [Constants.I18n.Text_On] = "On",
        [Constants.I18n.Text_Off] = "Off"
    };

    private static PropertyInfo LocalizerProperty => typeof(LanguageUtil).GetProperty(nameof(LanguageUtil.LocalizerInstance))!;

    [TestInitialize]
    public void Setup() {
        _previous = LanguageUtil.LocalizerInstance;
        _previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        var localizer = new Mock<ILocalizer>();
        localizer.Setup(item => item.GetLocalizedString(It.IsAny<string>()))
            .Returns((string key) => _strings.GetValueOrDefault(key, key));
        LocalizerProperty.SetValue(null, localizer.Object);
    }

    [TestCleanup]
    public void Cleanup() {
        LocalizerProperty.SetValue(null, _previous);
        CultureInfo.CurrentCulture = _previousCulture;
    }

    [TestMethod]
    public async Task StyleSummary_UsesSubmittedOptionsAfterFormReset() {
        var completion = new ResettableCompletionSource<IIntelliData?>();
        var vm = new StyleTransferAddTaskViewModel(new(true)) { IntelligentCTS = completion };
        vm.SelectedStyle.ImagePath = "style.png";
        vm.SourceFilePath = "source.png";
        vm.Strength = 35;
        vm.PreserveColor = true;
        vm.UseGpu = false;
        await vm.OnNextStepClickedAsync();
        var task = new StyleTransferTaskItem((StyleTransferData)(await completion.Task)!);
        using var cancellation = task.Cts;
        vm.Clean();
        Assert.AreEqual("Strength=35%; Colors=On; GPU=Off", task.ParametersText);
        Assert.AreEqual(100d, vm.Strength);
        Assert.IsFalse(vm.PreserveColor);
        Assert.IsTrue(vm.UseGpu);
    }

    [TestMethod]
    [DataRow(false, "Off")]
    [DataRow(true, "On")]
    public void EnhancementSummary_UsesRequestedOutputAndGpuChoice(bool useGpu, string expected) {
        var task = new SuperResolutionTaskItem(new SuperResolutionData("source.png", "", ".png", 512, 288,
            EnhanceMode.SuperResolution, 2, 1024, 576, useGpu));
        using var cancellation = task.Cts;
        Assert.AreEqual($"Output=1024×576; GPU={expected}", task.ParametersText);
    }

    [TestMethod]
    [DataRow(null, false, "29.97")]
    [DataRow(24, false, "24")]
    [DataRow(60, true, "60")]
    public void VideoSummary_ListsFpsAndInterpolationInlineWithOutput(int? outputFps, bool interpolate, string expectedFps) {
        var task = new SuperResolutionTaskItem(new SuperResolutionData("source.mp4", "", ".mp4", 512, 288,
            EnhanceMode.SuperResolution, 2, 1024, 576, false, sourceFrameRate: 29.97,
            outputFrameRate: outputFps, useFrameInterpolation: interpolate));
        using var cancellation = task.Cts;
        Assert.AreEqual($"Output=1024×576; GPU=Off · FPS: 29.97 → {expectedFps}"
            + (interpolate ? " · AI interpolation" : string.Empty), task.ParametersText);
        Assert.DoesNotContain('\n', task.ParametersText);
        Assert.DoesNotContain('\r', task.ParametersText);
    }

    [TestMethod]
    [DataRow(false, TaskStatus.RanToCompletion)]
    [DataRow(true, TaskStatus.RanToCompletion)]
    [DataRow(false, TaskStatus.Faulted)]
    [DataRow(true, TaskStatus.Faulted)]
    [DataRow(false, TaskStatus.Canceled)]
    [DataRow(true, TaskStatus.Canceled)]
    public void Timing_StartsOnlyWhenProcessing_AndRefreshesFinishedLanguage(bool style, TaskStatus finishedStatus) {
        var enhancement = new SuperResolutionTaskItem(new SuperResolutionData("source.png", "", ".png", 43, 21,
            EnhanceMode.QualityRestore, 1, 43, 21, false));
        var transfer = new StyleTransferTaskItem(new StyleTransferData("source.png", "", ".png", 43, 21,
            "style.png", "style", "", ".png"));
        using var enhancementCancellation = enhancement.Cts;
        using var transferCancellation = transfer.Cts;
        IntelligentTaskItem task = style ? transfer : enhancement;
        Assert.IsFalse(task.HasTiming); Assert.AreEqual(string.Empty, task.TimingText);
        if (style) transfer.Status = TaskStatus.WaitingToRun; else enhancement.Status = TaskStatus.WaitingToRun;
        Assert.IsFalse(task.HasTiming);
        if (style) transfer.Status = TaskStatus.Running; else enhancement.Status = TaskStatus.Running;
        Assert.IsTrue(task.HasTiming); StringAssert.Contains(task.TimingText, "elapsed=");
        if (style) transfer.Status = finishedStatus; else enhancement.Status = finishedStatus;
        string finished = task.TimingText;
        StringAssert.StartsWith(finished, "Elapsed=");
        task.RefreshTiming();
        Assert.AreEqual(finished, task.TimingText);
        _strings[Constants.I18n.Intelligent_Task_ElapsedTime] = "耗时={0}";
        _strings[Constants.I18n.Intelligent_Task_DurationSeconds] = "{0}秒";
        _strings[Constants.I18n.Intelligent_Task_DurationMinutes] = "{0}分{1}秒";
        _strings[Constants.I18n.Intelligent_Task_DurationHours] = "{0}时{1}分{2}秒";
        if (style) transfer.RefreshLanguage(); else enhancement.RefreshLanguage();
        StringAssert.StartsWith(task.TimingText, "耗时=");
        StringAssert.EndsWith(task.TimingText, "秒");
    }

    [TestMethod]
    [DataRow(-1d, false, "0s")]
    [DataRow(0d, false, "0s")]
    [DataRow(0.9d, false, "0s")]
    [DataRow(0.01d, true, "1s")]
    [DataRow(59.9d, false, "59s")]
    [DataRow(59.01d, true, "1m 0s")]
    [DataRow(60d, false, "1m 0s")]
    [DataRow(61d, false, "1m 1s")]
    [DataRow(1644d, false, "27m 24s")]
    [DataRow(3599d, false, "59m 59s")]
    [DataRow(3599.1d, true, "1h 0m 0s")]
    [DataRow(3600d, false, "1h 0m 0s")]
    [DataRow(3723d, false, "1h 2m 3s")]
    [DataRow(90061d, false, "25h 1m 1s")]
    public void Duration_UsesHourMinuteSecondUnitsAndCarriesAfterRounding(double seconds, bool roundUp, string expected) =>
        Assert.AreEqual(expected, IntelligentTaskItem.FormatDuration(TimeSpan.FromSeconds(seconds), roundUp));

    [TestMethod]
    public void Duration_UsesLocalizedUnitsWhenLanguageChanges() {
        var duration = TimeSpan.FromSeconds(3723);
        Assert.AreEqual("1h 2m 3s", IntelligentTaskItem.FormatDuration(duration));
        _strings[Constants.I18n.Intelligent_Task_DurationSeconds] = "{0}秒";
        _strings[Constants.I18n.Intelligent_Task_DurationMinutes] = "{0}分{1}秒";
        _strings[Constants.I18n.Intelligent_Task_DurationHours] = "{0}时{1}分{2}秒";
        Assert.AreEqual("1时2分3秒", IntelligentTaskItem.FormatDuration(duration));
        Assert.AreEqual("27分24秒", IntelligentTaskItem.FormatDuration(TimeSpan.FromSeconds(1644)));
    }

    [TestMethod]
    public void LanguageRefresh_UpdatesBothSummariesWithoutChangingOptions() {
        var style = new StyleTransferTaskItem(new StyleTransferData("source", "", ".png", 40, 20,
            "style", "", "", ".png", useGpu: true, strength: 0.5f, preserveColor: false));
        var enhancement = new SuperResolutionTaskItem(new SuperResolutionData("source", "", ".png", 40, 20,
            EnhanceMode.QualityRestore, 1, 40, 20, false));
        using var styleCancellation = style.Cts;
        using var enhancementCancellation = enhancement.Cts;
        int styleNotifications = 0, enhancementNotifications = 0;
        style.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(style.ParametersText)) styleNotifications++; };
        enhancement.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(enhancement.ParametersText)) enhancementNotifications++; };
        _strings[Constants.I18n.Intelligent_Style_TaskParameters] = "强度={0}; 原色={1}; GPU={2}";
        _strings[Constants.I18n.Intelligent_Enhance_TaskParameters] = "输出={0}×{1}; GPU={2}";
        _strings[Constants.I18n.Text_On] = "开";
        _strings[Constants.I18n.Text_Off] = "关";
        style.RefreshLanguage();
        enhancement.RefreshLanguage();
        Assert.AreEqual("强度=50%; 原色=关; GPU=开", style.ParametersText);
        Assert.AreEqual("输出=40×20; GPU=关", enhancement.ParametersText);
        Assert.AreEqual(1, styleNotifications);
        Assert.AreEqual(1, enhancementNotifications);
        Assert.AreEqual(0.5f, style.Data.Strength);
        Assert.IsFalse(style.Data.PreserveColor);
    }
}
