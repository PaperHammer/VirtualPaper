using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.WpSettingsPanel.Utils;

namespace VirtualPaper.UI.Test.T_WpSettings;

[TestClass]
public class WallpaperLoopEditorTests {
    [TestInitialize]
    public void Initialize() {
        _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "VirtualPaper.LoopEditor", Guid.NewGuid().ToString("N"))).FullName;
        _path = Path.Combine(_root,"groups.json");
        _store = new WallpaperLoopStore(_path);
        _editor = new WallpaperLoopEditor(_store);
    }
    [TestCleanup] public void Cleanup() => Directory.Delete(_root,true);

    [TestMethod]
    public async Task NewRenameAndSwitch_KeepDraftsUntilExplicitSave() {
        await _editor.LoadAsync();
        Assert.IsNull(_editor.Selected); Assert.IsFalse(_editor.IsDirty);
        var first = _editor.NewGroup("New group");
        var second = _editor.NewGroup("New group");
        Assert.AreEqual("New group (2)",second.Name);
        _editor.Select(first.Id);
        _editor.Update("  Nature  ");
        _editor.AddWallpapers(["image","video"]);
        _editor.Select(second.Id);
        Assert.AreEqual("New group (2)",_editor.Selected!.Name);
        _editor.Select(first.Id);
        Assert.AreEqual("  Nature  ",_editor.Selected!.Name);
        Assert.IsFalse(File.Exists(_path));
        await _editor.SaveAsync();
        Assert.IsFalse(_editor.IsDirty);
        Assert.AreEqual("Nature",_editor.Selected!.Name);
        var reopened = new WallpaperLoopEditor(new WallpaperLoopStore(_path));
        await reopened.LoadAsync();
        Assert.HasCount(2,reopened.Groups);
        var saved = reopened.Groups.Single(group => group.Id == first.Id);
        CollectionAssert.AreEqual(new[] { "image","video" },saved.WallpaperUids);
    }

    [TestMethod]
    public async Task Save_NotifiesOnlyAfterPublication_AndCanRetryAFailedNotification() {
        int notifications = 0;
        using var cancellation = new CancellationTokenSource();
        _editor = new(_store, async token => {
            Assert.IsFalse(token.CanBeCanceled, "An already published save must notify even if the dialog closes.");
            var saved = (await new WallpaperLoopStore(_path).LoadAsync()).Single();
            Assert.AreEqual("Changed", saved.Name);
            cancellation.Cancel();
            if (++notifications == 1) throw new IOException("Core is temporarily unavailable.");
        });
        await _editor.LoadAsync();
        var group = _editor.NewGroup("Changed");
        await Assert.ThrowsExactlyAsync<IOException>(() => _editor.SaveAsync(cancellation.Token));
        Assert.IsTrue(_editor.IsDirty);
        Assert.IsTrue(_editor.CanSave);
        Assert.AreEqual(group.Id, (await _store.LoadAsync()).Single().Id);
        await _editor.SaveAsync();
        Assert.AreEqual(2, notifications);
        Assert.IsFalse(_editor.IsDirty);
    }

    [TestMethod]
    public async Task FailedOrCancelledSave_DoesNotNotifyCore() {
        int notifications = 0;
        _editor = new(_store, _ => { notifications++; return Task.CompletedTask; });
        await _editor.LoadAsync();
        _editor.NewGroup("New");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _editor.SaveAsync(canceled.Token));
        Assert.AreEqual(0, notifications);
        await File.WriteAllTextAsync(_path, "{");
        await Assert.ThrowsExactlyAsync<System.Text.Json.JsonException>(() => _editor.SaveAsync());
        Assert.AreEqual(0, notifications);
        Assert.IsTrue(_editor.IsDirty);
    }

    [TestMethod]
    public async Task FailedNotification_UsesTheCommittedFileAsBaseline_WhenTheDraftIsChangedBack() {
        bool fail = false;
        _editor = new(_store, _ => fail ? Task.FromException(new IOException("Core is unavailable.")) : Task.CompletedTask);
        await _editor.LoadAsync();
        _editor.NewGroup("Original");
        await _editor.SaveAsync();
        _editor.Update("Changed");
        fail = true;
        await Assert.ThrowsExactlyAsync<IOException>(() => _editor.SaveAsync());
        Assert.AreEqual("Changed", (await _store.LoadAsync()).Single().Name);

        _editor.Update("Original");

        Assert.IsTrue(_editor.IsDirty, "The draft differs from the file that was already committed.");
        Assert.IsTrue(_editor.CanSave);
        fail = false;
        await _editor.SaveAsync();
        Assert.AreEqual("Original", (await _store.LoadAsync()).Single().Name);
        Assert.IsFalse(_editor.IsDirty);
        _editor.Update("Changed");
        Assert.IsTrue(_editor.IsDirty);
        _editor.Update("Original");
        Assert.IsFalse(_editor.IsDirty);
    }

    [TestMethod]
    public async Task Membership_AddDeduplicatesAndRemoveDoesNotAffectOtherGroups() {
        await _editor.LoadAsync();
        var first = _editor.NewGroup("Nature");
        Assert.AreEqual(3,_editor.AddWallpapers(["first","FIRST"," ","second","missing-uid"]));
        var second = _editor.NewGroup("Work");
        _editor.AddWallpapers(["first"]);
        _editor.Select(first.Id);
        Assert.AreEqual(0,_editor.AddWallpapers(["SECOND"]));
        Assert.IsTrue(_editor.RemoveWallpaper("FIRST"));
        Assert.IsFalse(_editor.RemoveWallpaper("unknown"));
        CollectionAssert.AreEqual(new[] { "second","missing-uid" },_editor.Selected!.WallpaperUids);
        _editor.Select(second.Id);
        CollectionAssert.AreEqual(new[] { "first" },_editor.Selected!.WallpaperUids);
        await _editor.SaveAsync();
        CollectionAssert.AreEqual(new[] { "second","missing-uid" },(await _store.LoadAsync()).Single(group => group.Id == first.Id).WallpaperUids);
    }

    [TestMethod]
    public async Task Reorder_PreservesGroupIdentityNameAndExactOrder() {
        await _editor.LoadAsync();
        var group = _editor.NewGroup("Nature"); _editor.AddWallpapers(["a","b","c"]);
        await _editor.SaveAsync();
        Assert.IsFalse(_editor.Reorder(["a","b","c"])); Assert.IsFalse(_editor.IsDirty);
        Assert.IsTrue(_editor.Reorder(["c","a","b"]));
        await _editor.SaveAsync();
        var loaded = (await _store.LoadAsync()).Single();
        Assert.AreEqual(group.Id,loaded.Id);
        Assert.AreEqual("Nature", loaded.Name);
        CollectionAssert.AreEqual(new[] { "c","a","b" },loaded.WallpaperUids);
    }

    [TestMethod]
    [DataRow("a,b")]
    [DataRow("a,a,c")]
    [DataRow("a,b,other")]
    public async Task InvalidReorder_LeavesSavedMembershipAndDirtyStateUnchanged(string order) {
        await _editor.LoadAsync(); _editor.NewGroup("Nature"); _editor.AddWallpapers(["a","b","c"]); await _editor.SaveAsync();
        Assert.Throws<ArgumentException>(() => _editor.Reorder(order.Split(',')));
        CollectionAssert.AreEqual(new[] { "a","b","c" },_editor.Selected!.WallpaperUids);
        Assert.IsFalse(_editor.IsDirty);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(" ")]
    [DataRow(" duplicate ")]
    public async Task InvalidNames_BlockSaveWithoutDroppingDraft(string name) {
        await _editor.LoadAsync(); _editor.NewGroup("Duplicate"); _editor.NewGroup("Second");
        _editor.Update(name);
        Assert.IsFalse(_editor.CanSave);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _editor.SaveAsync());
        Assert.AreEqual(name,_editor.Selected!.Name);
        Assert.IsTrue(_editor.IsDirty);
        Assert.IsFalse(File.Exists(_path));
    }

    [TestMethod]
    public async Task RevertingAnEdit_ClearsDirtyAndSelectionAloneDoesNotDirty() {
        await _editor.LoadAsync(); var first = _editor.NewGroup("Nature"); var second = _editor.NewGroup("Work"); await _editor.SaveAsync();
        byte[] before = await File.ReadAllBytesAsync(_path);
        _editor.Select(first.Id); _editor.Select(second.Id);
        Assert.IsFalse(_editor.IsDirty);
        Assert.IsFalse(_editor.Update("Work"));
        _editor.Update("Changed");
        Assert.IsTrue(_editor.IsDirty);
        _editor.Update("Work");
        Assert.IsFalse(_editor.IsDirty); Assert.IsFalse(_editor.CanSave);
        CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(_path));
    }

    [TestMethod]
    public async Task RestoringAGroupName_LeavesOtherGroupChangesTracked() {
        await _editor.LoadAsync();
        var first = _editor.NewGroup("First");
        var second = _editor.NewGroup("Second");
        await _editor.SaveAsync();
        _editor.Select(first.Id);
        _editor.Update("Changed");
        Assert.IsTrue(_editor.IsDirty); Assert.IsTrue(_editor.CanSave);
        _editor.Select(second.Id); _editor.Update("Other edit");
        _editor.Select(first.Id); _editor.Update("First");
        Assert.IsTrue(_editor.IsDirty, "Restoring one group must not clear another group's changes.");
        _editor.Select(second.Id); _editor.Update("Second");
        Assert.IsFalse(_editor.IsDirty); Assert.IsFalse(_editor.CanSave);
    }

    [TestMethod]
    public async Task RestoringMembershipOrderAndDisabledState_ClearsDirty() {
        await _editor.LoadAsync(); _editor.NewGroup("One"); _editor.AddWallpapers(["a", "b", "c"]);
        _editor.SetWallpaperEnabled("a", false); _editor.SetWallpaperEnabled("b", false);
        await _editor.SaveAsync();
        _editor.SetWallpaperEnabled("A", true); Assert.IsTrue(_editor.IsDirty);
        _editor.SetWallpaperEnabled("A", false);
        Assert.IsFalse(_editor.IsDirty, "Disabled membership has no ordering or casing significance.");
        _editor.MoveWallpaper("c", -1); Assert.IsTrue(_editor.IsDirty);
        _editor.MoveWallpaper("c", 1); Assert.IsFalse(_editor.IsDirty);
        _editor.RemoveWallpaper("c"); Assert.IsTrue(_editor.IsDirty);
        _editor.AddWallpapers(["C"]); Assert.IsFalse(_editor.IsDirty);
        _editor.Reorder(["c", "b", "a"]); Assert.IsTrue(_editor.IsDirty);
        _editor.Reorder(["a", "b", "c"]); Assert.IsFalse(_editor.IsDirty);
    }

    [TestMethod]
    public async Task CreatingThenDeletingDraft_ClearsDirtyWithoutRestoringDeletedSavedGroups() {
        await _editor.LoadAsync(); _editor.NewGroup("Temporary"); _editor.DeleteSelected();
        Assert.IsFalse(_editor.IsDirty); Assert.IsFalse(File.Exists(_path));
        var original = _editor.NewGroup("Original"); await _editor.SaveAsync();
        _editor.NewGroup("Another draft"); _editor.DeleteSelected();
        Assert.IsFalse(_editor.IsDirty); Assert.AreEqual(original.Id, _editor.Selected!.Id);
        _editor.DeleteSelected(); Assert.IsTrue(_editor.IsDirty);
        _editor.NewGroup("Original");
        Assert.IsTrue(_editor.IsDirty, "A replacement with a new identity does not restore the deleted group.");
    }

    [TestMethod]
    public async Task SuccessfulSave_UpdatesBaselineWithoutLosingLaterEdits() {
        await _editor.LoadAsync(); _editor.NewGroup("Original"); await _editor.SaveAsync();
        _editor.Update("Saved");
        var save = _editor.SaveAsync();
        _editor.Update("Later edit");
        await save;
        Assert.AreEqual("Saved", (await _store.LoadAsync()).Single().Name);
        Assert.AreEqual("Later edit", _editor.Selected!.Name); Assert.IsTrue(_editor.IsDirty);
        _editor.Update("Original"); Assert.IsTrue(_editor.IsDirty);
        _editor.Update("Saved"); Assert.IsFalse(_editor.IsDirty);
        _editor.Update("  Saved  "); Assert.IsFalse(_editor.IsDirty);
    }

    [TestMethod]
    public async Task DeleteGroups_SelectsNearestGroupAndPersistsEmptyCatalog() {
        await _editor.LoadAsync(); var first = _editor.NewGroup("One"); var second = _editor.NewGroup("Two"); var third = _editor.NewGroup("Three");
        await _editor.SaveAsync();
        _editor.Select(second.Id); _editor.DeleteSelected(); Assert.AreEqual(third.Id,_editor.Selected!.Id);
        _editor.DeleteSelected(); Assert.AreEqual(first.Id,_editor.Selected!.Id);
        _editor.DeleteSelected(); Assert.IsNull(_editor.Selected);
        Assert.IsTrue(_editor.CanSave);
        await _editor.SaveAsync(); Assert.IsEmpty(await _store.LoadAsync());
    }

    [TestMethod]
    public async Task FailedSave_KeepsDraftAndCanRetryAfterReleasingFile() {
        await _editor.LoadAsync(); var group = _editor.NewGroup("Original"); _editor.AddWallpapers(["first"]); await _editor.SaveAsync();
        byte[] before = await File.ReadAllBytesAsync(_path);
        _editor.Update("Edited"); _editor.AddWallpapers(["second"]);
        using (var locked = new FileStream(_path,FileMode.Open,FileAccess.Read,FileShare.Read)) {
            var error = await Assert.ThrowsAsync<Exception>(() => _editor.SaveAsync());
            Assert.IsTrue(error is IOException or UnauthorizedAccessException);
        }
        CollectionAssert.AreEqual(before,await File.ReadAllBytesAsync(_path));
        Assert.IsTrue(_editor.IsDirty); Assert.AreEqual("Edited",_editor.Selected!.Name);
        await _editor.SaveAsync();
        var saved = (await _store.LoadAsync()).Single();
        Assert.AreEqual(group.Id,saved.Id); Assert.AreEqual("Edited",saved.Name);
        CollectionAssert.AreEqual(new[] { "first","second" },saved.WallpaperUids);
        Assert.IsFalse(_editor.IsDirty);
        Assert.IsEmpty(Directory.GetFiles(_root,".*.tmp"));
    }

    [TestMethod]
    public async Task CanceledSave_KeepsUnsavedGroupAndDoesNotWriteCatalog() {
        await _editor.LoadAsync(); var group = _editor.NewGroup("Draft"); _editor.AddWallpapers(["wall"]);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _editor.SaveAsync(canceled.Token));
        Assert.AreEqual(group.Id,_editor.Selected!.Id); Assert.IsTrue(_editor.IsDirty);
        Assert.IsFalse(File.Exists(_path));
    }

    [TestMethod]
    public async Task DisableAndReenable_PreserveMembershipOrderAndOtherGroupsAcrossSave() {
        await _editor.LoadAsync();
        var first = _editor.NewGroup("One"); _editor.AddWallpapers(["a", "b", "c"]);
        var second = _editor.NewGroup("Two"); _editor.AddWallpapers(["b"]);
        await _editor.SaveAsync();
        _editor.Select(first.Id);
        Assert.IsTrue(_editor.SetWallpaperEnabled("B", false));
        CollectionAssert.AreEqual(new[] { "a", "b", "c" }, _editor.Selected!.WallpaperUids);
        await _editor.SaveAsync();
        var reloaded = await _store.LoadAsync();
        CollectionAssert.AreEqual(new[] { "B" }, reloaded.Single(group => group.Id == first.Id).DisabledWallpaperUids);
        Assert.IsEmpty(reloaded.Single(group => group.Id == second.Id).DisabledWallpaperUids);
        Assert.IsTrue(_editor.SetWallpaperEnabled("b", true));
        Assert.IsEmpty(_editor.Selected.DisabledWallpaperUids);
        CollectionAssert.AreEqual(new[] { "a", "b", "c" }, _editor.Selected.WallpaperUids);
    }

    [TestMethod]
    public async Task RepeatedOrUnknownStateChange_DoesNotDirtySavedGroup() {
        await _editor.LoadAsync(); _editor.NewGroup("One"); _editor.AddWallpapers(["a", "b"]);
        _editor.SetWallpaperEnabled("b", false); await _editor.SaveAsync();
        Assert.IsFalse(_editor.SetWallpaperEnabled("B", false));
        Assert.IsFalse(_editor.SetWallpaperEnabled("a", true));
        Assert.IsFalse(_editor.SetWallpaperEnabled("outside", false));
        Assert.IsFalse(_editor.SetWallpaperEnabled("outside", true));
        Assert.IsFalse(_editor.IsDirty);
    }

    [TestMethod]
    public async Task RemoveDisabledThenAddAgain_ClearsDisabledStateAndKeepsOtherMembership() {
        await _editor.LoadAsync(); _editor.NewGroup("One"); _editor.AddWallpapers(["a", "b"]);
        _editor.SetWallpaperEnabled("b", false);
        Assert.IsTrue(_editor.RemoveWallpaper("B"));
        Assert.IsEmpty(_editor.Selected!.DisabledWallpaperUids);
        CollectionAssert.AreEqual(new[] { "a" }, _editor.Selected.WallpaperUids);
        Assert.AreEqual(1, _editor.AddWallpapers(["b"]));
        await _editor.SaveAsync();
        Assert.IsEmpty((await _store.LoadAsync()).Single().DisabledWallpaperUids);
        CollectionAssert.AreEqual(new[] { "a", "b" }, _editor.Selected.WallpaperUids);
    }

    [TestMethod]
    public async Task MoveInStoredOrder_PreservesDisabledStateAndMovesAcrossBothStates() {
        await _editor.LoadAsync(); _editor.NewGroup("One"); _editor.AddWallpapers(["a", "b", "c", "d"]);
        _editor.SetWallpaperEnabled("b", false); _editor.SetWallpaperEnabled("d", false);
        Assert.IsFalse(_editor.MoveWallpaper("a", -1));
        Assert.IsFalse(_editor.MoveWallpaper("d", 1));
        Assert.IsFalse(_editor.MoveWallpaper("outside", 1));
        Assert.IsTrue(_editor.MoveWallpaper("c", -1));
        CollectionAssert.AreEqual(new[] { "a", "c", "b", "d" }, _editor.Selected!.WallpaperUids);
        Assert.IsTrue(_editor.MoveWallpaper("d", -1));
        CollectionAssert.AreEqual(new[] { "a", "c", "d", "b" }, _editor.Selected.WallpaperUids);
        await _editor.SaveAsync();
        var saved = (await _store.LoadAsync()).Single();
        CollectionAssert.AreEquivalent(new[] { "b", "d" }, saved.DisabledWallpaperUids);
        CollectionAssert.AreEqual(new[] { "a", "c", "d", "b" }, saved.WallpaperUids);
    }

    [TestMethod]
    public async Task ExistingCatalog_IsTheOnlySourceOfGroupsAndLoadingDoesNotWrite() {
        var defaults = new WallpaperLoopGroup { Name = "From user configuration", WallpaperUids = ["LCLvp-alpine-stillness"] };
        await _store.SaveAsync([defaults]);
        byte[] before = await File.ReadAllBytesAsync(_path);
        await _editor.LoadAsync();
        Assert.AreEqual(defaults.Id, _editor.Selected!.Id);
        Assert.IsFalse(_editor.IsDirty); Assert.IsFalse(_editor.CanSave);
        CollectionAssert.AreEqual(defaults.WallpaperUids, (await _store.LoadAsync()).Single().WallpaperUids);
        CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(_path));
        _editor.DeleteSelected(); await _editor.SaveAsync();
        await _editor.LoadAsync();
        Assert.IsEmpty(_editor.Groups);
        Assert.IsNull(_editor.Selected);
    }

    private string _root = null!,_path = null!;
    private WallpaperLoopStore _store = null!;
    private WallpaperLoopEditor _editor = null!;
}
