using VirtualPaper.UI.Services;
using Windows.System;

namespace VirtualPaper.UI.Test.T_UI;

[TestClass]
public class MainNavigationHistoryTests {
    [TestMethod]
    public void InitialAndRepeatedSelections_DoNotCreateABackDestination() {
        var history = new MainNavigationHistory();
        Assert.IsNull(history.Current);
        Assert.IsFalse(history.CanGoBack);
        history.RecordNavigation(typeof(string));
        history.RecordNavigation(typeof(string));
        Assert.AreEqual(typeof(string), history.Current);
        Assert.IsNull(history.Previous);
    }

    [TestMethod]
    public void Back_PopsHistoryWithoutRecordingAnotherForwardVisit() {
        var history = new MainNavigationHistory();
        history.RecordNavigation(typeof(string));
        history.RecordNavigation(typeof(int));
        history.RecordNavigation(typeof(int));
        history.RecordNavigation(typeof(bool));
        Assert.AreEqual(typeof(int), history.Previous);
        history.RecordBack(typeof(int));
        Assert.AreEqual(typeof(int), history.Current);
        Assert.AreEqual(typeof(string), history.Previous);
        history.RecordBack(typeof(string));
        Assert.IsFalse(history.CanGoBack);
        Assert.AreEqual(typeof(string), history.Current);
    }

    [TestMethod]
    public void UncommittedOrStaleBackRequest_LeavesHistoryUnchanged() {
        var history = new MainNavigationHistory();
        history.RecordNavigation(typeof(string));
        history.RecordNavigation(typeof(int));
        Type previous = history.Previous!;
        Assert.AreEqual(previous, history.Previous, "Reading a destination must not consume it before navigation succeeds.");
        history.RecordNavigation(typeof(bool));
        Assert.Throws<InvalidOperationException>(() => history.RecordBack(previous));
        Assert.AreEqual(typeof(bool), history.Current);
        Assert.AreEqual(typeof(int), history.Previous);
    }

    [TestMethod]
    public void NavigationAfterBack_DoesNotResurrectTheAbandonedForwardPage() {
        var history = new MainNavigationHistory();
        history.RecordNavigation(typeof(string));
        history.RecordNavigation(typeof(int));
        history.RecordNavigation(typeof(bool));
        history.RecordBack(typeof(int));
        history.RecordNavigation(typeof(double));
        history.RecordBack(typeof(int));
        history.RecordBack(typeof(string));
        Assert.IsFalse(history.CanGoBack);
    }

    [TestMethod]
    public void HistoryLimit_EvictsOnlyTheOldestDestinations() {
        var history = new MainNavigationHistory(2);
        history.RecordNavigation(typeof(string));
        history.RecordNavigation(typeof(int));
        history.RecordNavigation(typeof(bool));
        history.RecordNavigation(typeof(double));
        history.RecordBack(typeof(bool));
        history.RecordBack(typeof(int));
        Assert.IsFalse(history.CanGoBack);
        Assert.AreEqual(typeof(int), history.Current);
    }

    [TestMethod]
    public void DefaultLimit_IsBoundedAcrossRepeatedCycles() {
        var history = new MainNavigationHistory();
        for (int i = 0; i < 200; i++) history.RecordNavigation(i % 2 == 0 ? typeof(string) : typeof(int));
        int count = 0;
        while (history.Previous is { } previous) { history.RecordBack(previous); count++; }
        Assert.AreEqual(64, count);
    }

    [TestMethod]
    public void InvalidTargets_DoNotChangeTheCurrentPage() {
        var history = new MainNavigationHistory();
        Assert.Throws<InvalidOperationException>(() => history.RecordBack(typeof(string)));
        Assert.Throws<ArgumentNullException>(() => history.RecordNavigation(null!));
        Assert.Throws<ArgumentNullException>(() => history.RecordBack(null!));
        Assert.IsNull(history.Current);
        Assert.IsFalse(history.CanGoBack);
    }

    [TestMethod]
    [DataRow(VirtualKey.Left, VirtualKeyModifiers.Menu, true)]
    [DataRow(VirtualKey.Left, VirtualKeyModifiers.None, false)]
    [DataRow(VirtualKey.Left, VirtualKeyModifiers.Control, false)]
    [DataRow(VirtualKey.Left, VirtualKeyModifiers.Menu | VirtualKeyModifiers.Control, false)]
    [DataRow(VirtualKey.Left, VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, false)]
    [DataRow(VirtualKey.Left, VirtualKeyModifiers.Menu | VirtualKeyModifiers.Windows, false)]
    [DataRow(VirtualKey.Right, VirtualKeyModifiers.Menu, false)]
    [DataRow(VirtualKey.Back, VirtualKeyModifiers.None, false)]
    [DataRow(VirtualKey.Back, VirtualKeyModifiers.Menu, false)]
    public void OnlyAltLeft_IsAWindowBackShortcut(VirtualKey key, VirtualKeyModifiers modifiers, bool expected) =>
        Assert.AreEqual(expected, MainNavigationInput.IsBackShortcut(key, modifiers));

    [TestMethod]
    [DataRow(0x00010000L, true)]
    [DataRow(0x80010000L, true)]
    [DataRow(0x10010004L, true)]
    [DataRow(0x00020000L, false)]
    [DataRow(0x80020000L, false)]
    [DataRow(0x00080000L, false)]
    [DataRow(0L, false)]
    public void NativeCommand_IgnoresDeviceFlags_AndRejectsForwardAndMediaCommands(long command, bool expected) =>
        Assert.AreEqual(expected, MainNavigationInput.IsBackAppCommand(unchecked((nint)command)));
}
