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
