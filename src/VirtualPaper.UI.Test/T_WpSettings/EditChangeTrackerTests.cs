using VirtualPaper.WpSettingsPanel.Utils;

namespace VirtualPaper.UI.Test.T_WpSettings;

[TestClass]
public class EditChangeTrackerTests {
    [TestMethod]
    public void RevertingOneItem_DoesNotClearAnotherItemsChanges() {
        var tracker = new EditChangeTracker<string, Draft>();
        tracker.Reset([new("first", "One"), new("second", "Two")], Key);
        tracker.Check("first", saved => saved.Text == "Changed");
        tracker.Check("second", saved => saved.Text == "Another change");
        tracker.Check("first", saved => saved.Text == "One");
        Assert.IsTrue(tracker.HasChanges);
        tracker.Check("second", saved => saved.Text == "Two");
        Assert.IsFalse(tracker.HasChanges);
    }

    [TestMethod]
    public void NewThenDeletedItem_CancelsTheAdditionWithoutRequiringAComparison() {
        var tracker = new EditChangeTracker<string, Draft>();
        tracker.Check("new", _ => throw new InvalidOperationException("A new item has no baseline to compare."));
        Assert.IsTrue(tracker.HasChanges);
        tracker.Remove("new");
        Assert.IsFalse(tracker.HasChanges);
        tracker.Remove("unknown");
        Assert.IsFalse(tracker.HasChanges);
    }

    [TestMethod]
    public void DeletedSavedItem_RemainsChangedUntilRestored() {
        var tracker = new EditChangeTracker<string, Draft>();
        tracker.Reset([new("saved", "Original")], Key);
        tracker.Remove("saved");
        tracker.Check("new", _ => true);
        tracker.Remove("new");
        Assert.IsTrue(tracker.HasChanges, "Canceling a new item must not hide deletion of a saved one.");
        tracker.Check("saved", saved => saved.Text == "Original");
        Assert.IsFalse(tracker.HasChanges);
    }

    [TestMethod]
    public void CollectionReset_DetectsAddedRemovedAndEditedItemsWithoutDependingOnEnumerationOrder() {
        var tracker = new EditChangeTracker<string, Draft>();
        Draft[] saved = [new("same", "A"), new("edited", "B"), new("removed", "C")];
        Draft[] current = [new("edited", "Changed"), new("added", "D"), new("same", "A")];
        tracker.Reset(saved, current, Key, Same);
        Assert.IsTrue(tracker.HasChanges);
        tracker.Check("edited", baseline => baseline.Text == "B");
        tracker.Remove("added");
        Assert.IsTrue(tracker.HasChanges, "The missing saved item still requires saving.");
        tracker.Check("removed", baseline => baseline.Text == "C");
        Assert.IsFalse(tracker.HasChanges);
        tracker.Reset(saved, saved.Reverse(), Key, Same);
        Assert.IsFalse(tracker.HasChanges);
    }

    [TestMethod]
    public void AcceptingSavedSnapshot_RetainsEditsMadeAfterTheWriteStarted() {
        var tracker = new EditChangeTracker<string, Draft>();
        tracker.Reset([new("item", "Old")], Key);
        Draft[] written = [new("item", "Written")];
        Draft[] current = [new("item", "Later edit")];
        tracker.Reset(written, current, Key, Same);
        Assert.IsTrue(tracker.HasChanges);
        tracker.Check("item", baseline => baseline.Text == "Old");
        Assert.IsTrue(tracker.HasChanges, "The previous file contents are no longer the saved baseline.");
        tracker.Check("item", baseline => baseline.Text == "Written");
        Assert.IsFalse(tracker.HasChanges);
    }

    [TestMethod]
    public void CollectionReset_AfterAWriteRetainsDeletionAndAdditionMadeDuringTheWrite() {
        var tracker = new EditChangeTracker<string, Draft>();
        tracker.Reset([new("written", "Saved")], [new("new", "Pending")], Key, Same);
        tracker.Remove("new");
        Assert.IsTrue(tracker.HasChanges);
        tracker.Check("written", baseline => baseline.Text == "Saved");
        Assert.IsFalse(tracker.HasChanges);
    }

    [TestMethod]
    [DataRow("duplicate")]
    [DataRow("comparison")]
    [DataRow("enumeration")]
    public void FailedReset_PreservesThePreviousBaselineAndChanges(string failure) {
        var tracker = new EditChangeTracker<string, Draft>();
        tracker.Reset([new("item", "Original")], Key);
        tracker.Check("item", _ => false);
        Assert.Throws<Exception>(() => {
            if (failure == "duplicate") tracker.Reset([new("item", "A"), new("item", "B")], Key);
            else if (failure == "comparison") tracker.Reset([new("item", "New")], [new("item", "New")], Key,
                (_, _) => throw new InvalidOperationException("Comparison failed."));
            else tracker.Reset(BrokenSnapshot(), Key);
        });
        Assert.IsTrue(tracker.HasChanges);
        tracker.Check("item", baseline => baseline.Text == "Original");
        Assert.IsFalse(tracker.HasChanges);
    }

    [TestMethod]
    public void FailedComparison_DoesNotClearAnExistingChange() {
        var tracker = new EditChangeTracker<string, Draft>();
        tracker.Reset([new("item", "Saved")], Key);
        tracker.Check("item", _ => false);
        Assert.Throws<InvalidOperationException>(() => tracker.Check("item", _ => throw new InvalidOperationException()));
        Assert.IsTrue(tracker.HasChanges);
        tracker.Check("item", baseline => baseline.Text == "Saved");
        Assert.IsFalse(tracker.HasChanges);
    }

    [TestMethod]
    public void Reset_CapturesTheSavedInventoryOnceAndClearsOldDrafts() {
        var tracker = new EditChangeTracker<string, Draft>();
        var saved = new List<Draft> { new("item", "Saved") };
        tracker.Check("old-draft", _ => false);
        tracker.Reset(saved, Key);
        saved.Clear();
        tracker.Check("item", baseline => baseline.Text == "Saved");
        Assert.IsFalse(tracker.HasChanges);
        tracker.Remove("item");
        Assert.IsTrue(tracker.HasChanges);
        tracker.Clear();
        Assert.IsFalse(tracker.HasChanges);
        tracker.Check("item", _ => throw new InvalidOperationException("Cleared baselines must not be retained."));
        Assert.IsTrue(tracker.HasChanges);
    }

    private static IEnumerable<Draft> BrokenSnapshot() {
        yield return new("item", "Incomplete replacement");
        throw new IOException("Snapshot enumeration failed.");
    }

    private static string Key(Draft item) => item.Id;
    private static bool Same(Draft saved, Draft current) => saved.Text == current.Text;
    private sealed record Draft(string Id, string Text);
}
