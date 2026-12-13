using System.Runtime.CompilerServices;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.WpSettingsPanel.Utils;

namespace VirtualPaper.UI.Test.T_WpSettings;

[TestClass]
public class WallpaperLoopQueryTests {
    [TestMethod]
    public void MemberList_ContainsOnlyEnabledAndDisabledMembersWithoutChangingStoredOrder() {
        var entries = Entries();
        var group = new WallpaperLoopGroup { Name = "One", WallpaperUids = ["c", "B", "a"], DisabledWallpaperUids = ["b"] };
        var result = new WallpaperLoopQuery(entries, _ => false).Search(group, "", false);
        CollectionAssert.AreEqual(new[] { "c", "B", "a" }, result.ToArray());
        CollectionAssert.AreEqual(new[] { "c", "B", "a" }, group.WallpaperUids);
        CollectionAssert.AreEqual(new[] { "outside", "c", "b", "a" }, entries.Select(entry => entry.Uid).ToArray());
    }

    [TestMethod]
    public void SearchAndFavorites_ApplyToBothMemberStatesAndKeepGroupOrder() {
        var group = new WallpaperLoopGroup { WallpaperUids = ["c", "a", "b"], DisabledWallpaperUids = ["b"] };
        var query = new WallpaperLoopQuery(Entries(), uid => uid != "a");
        CollectionAssert.AreEqual(new[] { "c", "b" }, query.Search(group, " ARTIST ", true).ToArray());
        CollectionAssert.AreEqual(new[] { "a" }, query.Search(group, "alpha", false).ToArray());
        Assert.IsEmpty(query.Search(group, "alpha", true));
        Assert.IsEmpty(query.Search(group, "unmatched", false));
    }

    [TestMethod]
    public void MissingMembers_RemainManageableButNeverBypassSearchOrFavorites() {
        var group = new WallpaperLoopGroup { WallpaperUids = ["lost-enabled", "b", "lost-disabled"], DisabledWallpaperUids = ["lost-disabled"] };
        var query = new WallpaperLoopQuery(Entries(), _ => true);
        CollectionAssert.AreEqual(new[] { "lost-enabled", "b", "lost-disabled" }, query.Search(group, "", false).ToArray());
        CollectionAssert.AreEqual(new[] { "lost-enabled", "lost-disabled" }, query.Search(group, " LOST ", false).ToArray());
        Assert.IsEmpty(query.Search(group, "lost", true));
        CollectionAssert.AreEqual(new[] { "b" }, query.Search(group, "", true).ToArray());
    }

    [TestMethod]
    public void StateChangesAndGroupSwitches_DoNotLeaveStaleMembershipInCachedInventory() {
        var group = new WallpaperLoopGroup { WallpaperUids = ["c", "b"] };
        int favoriteReads = 0;
        var query = new WallpaperLoopQuery(Entries(), _ => { favoriteReads++; return true; });
        CollectionAssert.AreEqual(new[] { "c", "b" }, query.Search(group, "", false).ToArray());
        CollectionAssert.AreEqual(new[] { "c", "b" }, query.Search(group with { DisabledWallpaperUids = ["c"] }, "", false).ToArray());
        CollectionAssert.AreEqual(new[] { "b" }, query.Search(group with { WallpaperUids = ["b"] }, "", false).ToArray());
        Assert.IsEmpty(query.Search(new WallpaperLoopGroup(), "", false));
        Assert.AreEqual(4, favoriteReads);
    }

    [TestMethod]
    [DataRow(0)] [DataRow(1)] [DataRow(2)] [DataRow(3)] [DataRow(5)]
    public void Covers_UseAtMostThreeRealImagesAndNeverRepeatToFillLayers(int count) {
        var entries = Enumerable.Range(0, count).Select(index => new WallpaperIndexEntry {
            Uid = index.ToString(), ThumbnailPath = $"C:/library/{index}.jpg"
        }).ToDictionary(entry => entry.Uid);
        var group = new WallpaperLoopGroup { Name = "Nature", WallpaperUids = entries.Keys.ToArray() };
        var row = new WallpaperLoopGroupListItem(group.Id);
        row.Update(group, entries, $"{count} wallpapers");
        Assert.AreEqual(count > 0 ? "C:/library/0.jpg" : "", row.FirstCover);
        Assert.AreEqual(count > 1, row.HasSecondCover);
        Assert.AreEqual(count > 2, row.HasThirdCover);
        Assert.AreEqual(count > 1 ? "C:/library/1.jpg" : "", row.SecondCover);
        Assert.AreEqual(count > 2 ? "C:/library/2.jpg" : "", row.ThirdCover);
        Assert.AreEqual($"{count} wallpapers", row.Summary);
    }

    [TestMethod]
    public void Covers_SkipUnavailableAndDuplicatePathsAndRefreshAfterReorderOrRemoval() {
        var entries = new Dictionary<string, WallpaperIndexEntry> {
            ["a"] = new() { Uid = "a", ThumbnailPath = "C:/a.jpg" },
            ["copy"] = new() { Uid = "copy", ThumbnailPath = "C:/a.jpg" },
            ["b"] = new() { Uid = "b", ThumbnailPath = "C:/b.jpg" },
            ["empty"] = new() { Uid = "empty", ThumbnailPath = "" }
        };
        var group = new WallpaperLoopGroup { Name = "Nature", WallpaperUids = ["missing", "a", "copy", "empty", "b"] };
        var row = new WallpaperLoopGroupListItem(group.Id);
        row.Update(group, entries, "5 wallpapers");
        Assert.AreEqual("C:/a.jpg", row.FirstCover); Assert.AreEqual("C:/b.jpg", row.SecondCover);
        Assert.IsFalse(row.HasThirdCover);
        row.Update(group with { WallpaperUids = ["b", "a"] }, entries, "2 wallpapers");
        Assert.AreEqual("C:/b.jpg", row.FirstCover); Assert.AreEqual("C:/a.jpg", row.SecondCover);
        row.Update(group with { WallpaperUids = [] }, entries, "0 wallpapers");
        Assert.AreEqual("", row.FirstCover); Assert.IsFalse(row.HasSecondCover); Assert.IsFalse(row.HasThirdCover);
    }

    [TestMethod]
    public void CanceledQuery_DoesNotPublishPartialResultsOrAlterTheGroup() {
        var group = new WallpaperLoopGroup { WallpaperUids = ["c", "b"], DisabledWallpaperUids = ["b"] };
        var query = new WallpaperLoopQuery(Entries(), _ => true);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => query.Search(group, "", false, canceled.Token));
        CollectionAssert.AreEqual(new[] { "c", "b" }, group.WallpaperUids);
        CollectionAssert.AreEqual(new[] { "b" }, group.DisabledWallpaperUids);
        CollectionAssert.AreEqual(new[] { "c", "b" }, query.Search(group, "", false).ToArray());
    }

    [TestMethod]
    public void AddPicker_ExcludesEnabledAndDisabledMembersAndAppliesSearchAndFavorites() {
        var query = new WallpaperLoopQuery(Entries(), uid => uid != "outside");
        var group = new WallpaperLoopGroup { WallpaperUids = ["A", "b"], DisabledWallpaperUids = ["b"] };
        CollectionAssert.AreEqual(new[] { "outside", "c" }, query.SearchAvailable(group, "", false).Select(entry => entry.Uid).ToArray());
        CollectionAssert.AreEqual(new[] { "c" }, query.SearchAvailable(group, "", true).Select(entry => entry.Uid).ToArray());
        CollectionAssert.AreEqual(new[] { "outside" }, query.SearchAvailable(group, "lake", false).Select(entry => entry.Uid).ToArray());
        Assert.IsEmpty(query.SearchAvailable(group, "alpha", false));
        Assert.IsEmpty(query.SearchAvailable(group, "lake", true));
        CollectionAssert.AreEqual(new[] { "A", "b" }, group.WallpaperUids);
    }

    [TestMethod]
    public void AddPicker_RecomputesAvailableMembersForEachGroupAndHonorsCancellation() {
        var query = new WallpaperLoopQuery(Entries(), _ => true);
        var group = new WallpaperLoopGroup { WallpaperUids = ["c", "b"] };
        CollectionAssert.AreEqual(new[] { "a", "outside" }, query.SearchAvailable(group, "", false).Select(entry => entry.Uid).ToArray());
        Assert.HasCount(4, query.SearchAvailable(new WallpaperLoopGroup(), "", false));
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => query.SearchAvailable(group, "", false, canceled.Token));
        CollectionAssert.AreEqual(new[] { "c", "b" }, group.WallpaperUids);
    }

    [TestMethod]
    public void RowState_ObserversAlwaysSeeConsistentMembershipAndRepeatedRefreshDoesNotNotify() {
        var row = new WallpaperLoopWallpaperItem("a", null);
        var changes = new List<string>();
        row.PropertyChanged += (_, args) => {
            Assert.IsFalse(row.IsEnabled && !row.IsInGroup);
            Assert.AreEqual(!row.IsInGroup, row.CanAdd);
            changes.Add(args.PropertyName!);
        };
        row.SetMembership(true, true);
        Assert.IsTrue(row.IsEnabled); Assert.IsFalse(row.CanAdd);
        changes.Clear(); row.SetMembership(true, false);
        CollectionAssert.AreEqual(new[] { "IsEnabled", "StatusText" }, changes);
        Assert.IsTrue(row.IsInGroup); Assert.IsFalse(row.IsEnabled);
        changes.Clear(); row.SetMembership(true, false);
        Assert.IsEmpty(changes);
        row.SetMembership(true, true); row.SetMembership(false, true);
        Assert.IsFalse(row.IsEnabled); Assert.IsTrue(row.CanAdd);
    }

    [TestMethod]
    public void RecycledCoverRow_DoesNotKeepInventoryUnrelatedMetadataOrMemberArrayAlive() {
        var row = new WallpaperLoopGroupListItem("cover");
        var retained = PopulateCoverRow(row);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Assert.IsFalse(retained.Inventory.IsAlive, "A tile must retain cover paths, not the complete inventory.");
        Assert.IsFalse(retained.Metadata.IsAlive, "A tile must not retain unrelated wallpaper metadata.");
        Assert.IsFalse(retained.Members.IsAlive, "A tile must not retain its group's full member array.");
        Assert.AreEqual("C:/cover.jpg", row.FirstCover);
        GC.KeepAlive(row);
    }

    [TestMethod]
    public void CoverRow_RefreshesChangedInventoryWithoutReloadingUnchangedImagePaths() {
        var group = new WallpaperLoopGroup { WallpaperUids = ["a"] };
        var row = new WallpaperLoopGroupListItem(group.Id);
        var changes = new List<string>();
        row.PropertyChanged += (_, args) => changes.Add(args.PropertyName!);
        row.Update(group, new Dictionary<string, WallpaperIndexEntry> { ["a"] = new() { ThumbnailPath = "C:/first.jpg" } }, "1");
        changes.Clear();
        row.Update(group, new Dictionary<string, WallpaperIndexEntry> { ["a"] = new() { ThumbnailPath = "C:/first.jpg" } }, "1");
        Assert.IsEmpty(changes);
        row.Update(group, new Dictionary<string, WallpaperIndexEntry> { ["a"] = new() { ThumbnailPath = "C:/changed.jpg" } }, "1");
        CollectionAssert.AreEqual(new[] { "FirstCover" }, changes);
        Assert.AreEqual("C:/changed.jpg", row.FirstCover);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Inventory, WeakReference Metadata, WeakReference Members) PopulateCoverRow(WallpaperLoopGroupListItem row) {
        var unrelated = new WallpaperIndexEntry { Uid = "unrelated", Description = new string('x', 4096) };
        var entries = new Dictionary<string, WallpaperIndexEntry> {
            ["cover"] = new() { Uid = "cover", ThumbnailPath = "C:/cover.jpg" }, ["unrelated"] = unrelated
        };
        var group = new WallpaperLoopGroup { WallpaperUids = ["cover"] };
        row.Update(group, entries, "1 wallpaper");
        return (new WeakReference(entries), new WeakReference(unrelated), new WeakReference(group.WallpaperUids));
    }

    private static WallpaperIndexEntry[] Entries() => [
        new() { Uid = "outside", Title = "Lake", Author = "Artist" },
        new() { Uid = "c", Title = "Mountain", Author = "Artist" },
        new() { Uid = "b", Title = "Lake", Author = "Artist" },
        new() { Uid = "a", Title = "Alpha", Author = "Artist" }
    ];
}
