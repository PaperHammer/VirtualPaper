using VirtualPaper.Common.Utils;
using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.IntelligentPanel.ViewModels;
using VirtualPaper.UIComponent.Data;
using VirtualPaper.UIComponent.Utils;

namespace VirtualPaper.UI.Test.T_Intelligent;

[TestClass]
public class StyleTransferOptionsTests {
    [TestMethod]
    public async Task Options_AreCapturedPerTaskAndResetForNewTask() {
        var completion = new ResettableCompletionSource<IIntelliData?>();
        var vm = new StyleTransferAddTaskViewModel(new UiHardwareAccelerationPolicy(true)) { IntelligentCTS = completion };
        vm.SelectedStyle.ImagePath = "custom.png"; vm.SourceFilePath = "source.png";
        vm.Strength = 35; vm.PreserveColor = true; vm.UseGpu = false;
        Assert.IsTrue(vm.CanUseEnhancementGpu);
        await vm.OnNextStepClickedAsync();
        var data = (StyleTransferData)(await completion.Task)!;
        vm.Clean();
        Assert.AreEqual(0.35f, data.Strength); Assert.IsTrue(data.PreserveColor);
        Assert.IsFalse(data.UseGpu);
        Assert.AreEqual(100d, vm.Strength); Assert.IsFalse(vm.PreserveColor);
        Assert.IsTrue(vm.UseGpu); Assert.IsTrue(vm.CanUseEnhancementGpu);
    }

    [TestMethod]
    public void Strength_IsBoundedAndZeroDisablesEnhancementGpu() {
        var vm = new StyleTransferAddTaskViewModel(new UiHardwareAccelerationPolicy(true));
        vm.Strength = -10; Assert.AreEqual(0d, vm.Strength); Assert.IsFalse(vm.CanUseEnhancementGpu);
        vm.Strength = double.NaN; Assert.AreEqual(0d, vm.Strength);
        vm.Strength = 150; Assert.AreEqual(100d, vm.Strength); Assert.IsTrue(vm.CanUseEnhancementGpu);
    }

    [TestMethod]
    [DataRow(-0.1f)]
    [DataRow(1.1f)]
    [DataRow(float.NaN)]
    public void InvalidStrength_IsRejected(float strength) => Assert.Throws<ArgumentOutOfRangeException>(() =>
        new StyleTransferData("source", "", ".png", 10, 10, "style", "", "", ".png", strength: strength));
}
