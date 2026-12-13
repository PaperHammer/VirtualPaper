using VirtualPaper.UIComponent.Utils;

namespace VirtualPaper.UIComponent.Test.T_UIComponent;

[TestClass]
public class GroupedFileOpenPickerTests {
    [TestMethod]
    public void Filters_PreserveLabelsOrderAndExtensionGroups() {
        var filters = GroupedFileOpenPicker.BuildFilters(new Dictionary<string, string[]> {
            ["全部支持的文件"] = [".png", ".mp4", ".mkv"],
            ["Images"] = [".png"],
            ["Videos"] = [".mp4", ".mkv"]
        });
        Assert.HasCount(3, filters);
        Assert.AreEqual("全部支持的文件", filters[0].Name);
        Assert.AreEqual("*.png;*.mp4;*.mkv", filters[0].Spec);
        Assert.AreEqual("*.png", filters[1].Spec);
        Assert.AreEqual("*.mp4;*.mkv", filters[2].Spec);
    }

    [TestMethod]
    public void Wildcard_UsesTheNativeAllFilesPattern() =>
        Assert.AreEqual("*.*", GroupedFileOpenPicker.BuildFilters(new Dictionary<string, string[]> { ["All"] = ["*"] })[0].Spec);
}
