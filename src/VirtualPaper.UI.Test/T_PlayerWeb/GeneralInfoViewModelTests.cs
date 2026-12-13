using VirtualPaper.Models.Cores;
using VirtualPaper.PlayerWeb.Core.ViewModels;

namespace VirtualPaper.UI.Test.T_PlayerWeb;

[TestClass]
public class GeneralInfoViewModelTests {
    [TestMethod]
    [DataRow("FUnknown")]
    [DataRow("729:512")]
    public void Details_ShowsNearestCommonRatioWithoutChangingMetadata(string storedRatio) {
        var data = new WpBasicData { AspectRatio = storedRatio, Resolution = "729 * 512" };
        var viewModel = new GeneralInfoViewModel(data);

        Assert.AreEqual("729:512 (≈ 3:2)", viewModel.AspectRatio);
        Assert.AreEqual(storedRatio, data.AspectRatio);
    }

    [TestMethod]
    public void Tags_UseTheSameSplitAndOrderAsTheLibrary_IncludePersonalTags_AndNeverReturnAuthors() {
        var data = new WpBasicData { Authors = "Different author", Tags = "z; Alpha，alpha\r\nBeta" };
        var model = new GeneralInfoViewModel(data, ["Gamma", "Beta"]);
        CollectionAssert.AreEqual(new[] { "Alpha", "Beta", "Gamma", "z" }, model.TagList);
        Assert.AreEqual("Alpha;Beta;Gamma;z", model.Tags);
        Assert.AreEqual("Different author", model.Authors);
        Assert.AreEqual("z; Alpha，alpha\r\nBeta", data.Tags, "Personal tags must not enter source metadata");
    }

    [TestMethod]
    public void Authors_DisplayAsSemicolonSeparatedNames_WithoutChangingMetadata() {
        var data = new WpBasicData { Authors = " Alice ;; Bob ; " };
        var model = new GeneralInfoViewModel(data);

        Assert.AreEqual("Alice; Bob", model.AuthorDisplayText);
        Assert.IsTrue(model.IsAuthorListVisible);
        Assert.AreEqual(" Alice ;; Bob ; ", data.Authors);
    }

    [TestMethod]
    public void UpdatingTheExistingInformationModel_NotifiesBindings_AndClearsRemovedContent() {
        var data = new WpBasicData { Title = "Before", Desc = "Description", Authors = "Author", Tags = "Source" };
        var model = new GeneralInfoViewModel(data, ["Personal"]);
        var changed = new List<string>();
        model.PropertyChanged += (_, args) => changed.Add(args.PropertyName!);
        data.Title = "After"; data.Desc = data.Authors = data.Tags = "";
        model.UpdateData(data, []);
        Assert.AreEqual("After", model.Title);
        Assert.IsFalse(model.IsDescVisible);
        Assert.IsFalse(model.IsAuthorListVisible);
        Assert.IsFalse(model.IsTagListVisible);
        Assert.IsEmpty(model.TagList);
        Assert.IsEmpty(model.AuthorList);
        Assert.AreEqual("", model.AuthorDisplayText);
        CollectionAssert.Contains(changed, nameof(model.AuthorDisplayText));
        CollectionAssert.Contains(changed, nameof(model.TagList));
        CollectionAssert.Contains(changed, nameof(model.IsTagListVisible));
        CollectionAssert.Contains(changed, nameof(model.Title));
    }

    [TestMethod]
    public void Tags_PreserveLongTextWithoutACharacterLimit() {
        string tag = string.Concat(Enumerable.Repeat("完整标签🌟", 80));
        var model = new GeneralInfoViewModel(new WpBasicData { Tags = tag });
        Assert.HasCount(1, model.TagList);
        Assert.AreEqual(tag, model.TagList[0]);
        Assert.AreEqual(tag, model.Tags);
    }
}
