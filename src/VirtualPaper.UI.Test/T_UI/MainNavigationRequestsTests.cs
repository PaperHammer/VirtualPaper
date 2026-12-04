using VirtualPaper.UI.Services;

namespace VirtualPaper.UI.Test.T_UI;

[TestClass]
public class MainNavigationRequestsTests {
    [TestMethod]
    public void DeferredRequests_ScheduleOnceAndKeepOnlyTheLatestTarget() {
        var requests = new MainNavigationRequests();
        Assert.IsTrue(requests.Submit(new(typeof(LibraryPage))));
        Assert.IsFalse(requests.Submit(new(typeof(ProjectsPage))));
        Assert.IsFalse(requests.Submit(new(typeof(SettingsPage))));
        Assert.IsFalse(requests.IsProcessing, "A queued callback has not started executing navigation yet.");

        Assert.IsTrue(requests.TryTake(out var latest));
        Assert.AreEqual(typeof(SettingsPage), latest.Page);
        Assert.IsFalse(requests.TryTake(out _));
        Assert.IsTrue(requests.IsProcessing, "Taking a request must not release the active processor.");
        requests.Complete();
        Assert.IsTrue(requests.Submit(new(typeof(LibraryPage))), "The next batch must request processing again.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QueuedBack_DoesNotBlockAnImmediateProjectRequest(bool alreadyOnProjects) {
        var history = new MainNavigationHistory();
        history.RecordNavigation(typeof(LibraryPage));
        history.RecordNavigation(alreadyOnProjects ? typeof(ProjectsPage) : typeof(SettingsPage));
        var requests = new MainNavigationRequests();
        Assert.IsTrue(requests.Submit(MainNavigationRequest.Back));
        Assert.IsFalse(requests.Submit(new(typeof(ProjectsPage))));
        Assert.IsFalse(requests.IsProcessing, "A synchronous project selection must be able to drain pending work immediately.");

        Assert.IsTrue(requests.TryTake(out var latest));
        Assert.IsFalse(latest.IsBack);
        Assert.AreEqual(typeof(ProjectsPage), latest.Page);
        history.RecordNavigation(latest.Page!);
        requests.Complete();

        // 同步导航已经完成；先前排队的回调稍后执行时没有旧返回请求可重放
        Assert.IsFalse(requests.TryTake(out _));
        Assert.IsFalse(requests.IsProcessing);
        Assert.AreEqual(typeof(ProjectsPage), history.Current);
        Assert.AreEqual(alreadyOnProjects ? typeof(LibraryPage) : typeof(SettingsPage), history.Previous);
    }

    [TestMethod]
    [DataRow(typeof(LibraryPage))]
    [DataRow(typeof(ProjectsPage))]
    [DataRow(typeof(IntelligentPage))]
    public void ReentrantSelections_ReplacePendingTarget_EvenWhenLatestMatchesCurrentOrActivePage(Type finalPage) {
        var history = new MainNavigationHistory();
        history.RecordNavigation(typeof(LibraryPage));
        var requests = new MainNavigationRequests();
        Assert.IsTrue(requests.Submit(new(typeof(ProjectsPage))));
        Assert.IsTrue(requests.TryTake(out var active));

        // 模拟页面构造或选中事件重入；当前处理尚未提交历史，不能据此丢掉最后一次请求
        Assert.IsFalse(requests.Submit(new(typeof(SettingsPage))));
        Assert.IsFalse(requests.Submit(new(finalPage)));
        history.RecordNavigation(active.Page!);

        Assert.IsTrue(requests.TryTake(out var latest));
        Assert.AreEqual(finalPage, latest.Page);
        history.RecordNavigation(latest.Page!);
        Assert.IsFalse(requests.TryTake(out _));
        Assert.AreEqual(finalPage, history.Current);
        Assert.AreEqual(finalPage == typeof(ProjectsPage) ? typeof(LibraryPage) : typeof(ProjectsPage), history.Previous);
    }

    [TestMethod]
    public void BackDuringFirstNavigation_ResolvesDestinationAfterActiveNavigationCommits() {
        var history = new MainNavigationHistory();
        history.RecordNavigation(typeof(LibraryPage));
        var requests = new MainNavigationRequests();
        Assert.IsTrue(requests.Submit(new(typeof(ProjectsPage))));
        Assert.IsTrue(requests.TryTake(out var active));
        Assert.IsFalse(history.CanGoBack);
        Assert.IsFalse(requests.Submit(MainNavigationRequest.Back));

        history.RecordNavigation(active.Page!);
        Assert.IsTrue(requests.TryTake(out var latest));
        Assert.IsTrue(latest.IsBack);
        Assert.IsNull(latest.Page, "A queued Back must not capture a stale destination.");
        history.RecordBack(history.Previous!);
        Assert.AreEqual(typeof(LibraryPage), history.Current);
        Assert.IsFalse(history.CanGoBack);
        Assert.IsFalse(requests.TryTake(out _));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NativeBackAndSidebarSelection_RespectArrivalOrderBeforeDeferredProcessing(bool backArrivesLast) {
        var history = new MainNavigationHistory();
        history.RecordNavigation(typeof(LibraryPage));
        history.RecordNavigation(typeof(ProjectsPage));
        var requests = new MainNavigationRequests();
        var forward = new MainNavigationRequest(typeof(SettingsPage));
        Assert.IsTrue(requests.Submit(backArrivesLast ? forward : MainNavigationRequest.Back));
        Assert.IsFalse(requests.Submit(backArrivesLast ? MainNavigationRequest.Back : forward));

        Assert.IsTrue(requests.TryTake(out var latest));
        if (latest.IsBack) history.RecordBack(history.Previous!);
        else history.RecordNavigation(latest.Page!);
        Assert.AreEqual(backArrivesLast ? typeof(LibraryPage) : typeof(SettingsPage), history.Current);
        Assert.IsFalse(requests.TryTake(out _), "A deferred callback must not replay the replaced request.");
    }

    [TestMethod]
    public void RepeatedPendingBack_ConsumesOnlyOneHistoryEntry() {
        var history = new MainNavigationHistory();
        history.RecordNavigation(typeof(LibraryPage));
        history.RecordNavigation(typeof(ProjectsPage));
        history.RecordNavigation(typeof(SettingsPage));
        var requests = new MainNavigationRequests();
        Assert.IsTrue(requests.Submit(MainNavigationRequest.Back));
        for (int i = 0; i < 100; i++) Assert.IsFalse(requests.Submit(MainNavigationRequest.Back));

        Assert.IsTrue(requests.TryTake(out var latest));
        Assert.IsTrue(latest.IsBack);
        history.RecordBack(history.Previous!);
        Assert.AreEqual(typeof(ProjectsPage), history.Current);
        Assert.AreEqual(typeof(LibraryPage), history.Previous);
        Assert.IsFalse(requests.TryTake(out _));
    }

    [TestMethod]
    public void FailedActiveNavigation_DoesNotLoseTheLatestPendingTargetOrEnterHistory() {
        var history = new MainNavigationHistory();
        history.RecordNavigation(typeof(LibraryPage));
        var requests = new MainNavigationRequests();
        Assert.IsTrue(requests.Submit(new(typeof(ProjectsPage))));
        Assert.IsTrue(requests.TryTake(out _));
        Assert.IsFalse(requests.Submit(new(typeof(SettingsPage))));
        Assert.IsFalse(requests.Submit(new(typeof(IntelligentPage))));
        // 当前导航失败，不提交历史；同一处理者继续消费最后一个目标
        Assert.IsTrue(requests.TryTake(out var latest));
        history.RecordNavigation(latest.Page!);
        Assert.AreEqual(typeof(IntelligentPage), history.Current);
        Assert.AreEqual(typeof(LibraryPage), history.Previous);
        Assert.IsFalse(requests.TryTake(out _));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void StopBeforeOrDuringNavigation_DiscardsPendingWorkAndRejectsLaterRequests(bool hasStarted) {
        var requests = new MainNavigationRequests();
        Assert.IsTrue(requests.Submit(new(typeof(ProjectsPage))));
        if (hasStarted) Assert.IsTrue(requests.TryTake(out _));
        Assert.IsFalse(requests.Submit(new(typeof(SettingsPage))));
        requests.Stop();
        Assert.IsFalse(requests.TryTake(out _));
        Assert.IsFalse(requests.Submit(MainNavigationRequest.Back));
        requests.Complete();
        Assert.IsTrue(requests.IsStopped);
        Assert.IsFalse(requests.IsProcessing);
        Assert.IsFalse(requests.Submit(new(typeof(LibraryPage))));
    }

    [TestMethod]
    public void InvalidForwardRequest_DoesNotScheduleOrReplaceValidPendingWork() {
        var requests = new MainNavigationRequests();
        Assert.Throws<ArgumentNullException>(() => requests.Submit(default));
        Assert.IsFalse(requests.IsProcessing);
        Assert.IsFalse(requests.TryTake(out _));
        Assert.IsTrue(requests.Submit(new(typeof(SettingsPage))));
        Assert.Throws<ArgumentNullException>(() => requests.Submit(default));
        Assert.IsTrue(requests.TryTake(out var latest));
        Assert.AreEqual(typeof(SettingsPage), latest.Page);
    }

    private sealed class LibraryPage { }
    private sealed class ProjectsPage { }
    private sealed class SettingsPage { }
    private sealed class IntelligentPage { }
}
