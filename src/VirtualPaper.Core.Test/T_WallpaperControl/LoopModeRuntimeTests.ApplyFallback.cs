using Moq;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class LoopModeRuntimeTests {
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PreparationFailure_StopsWithoutApplyRetries_AndAllowsManualRecovery(bool groupReadFails) {
        UseEditableGroup();
        await StartAsync();
        _loop.SetPaused(true);
        var failure = new InvalidOperationException("Wallpaper source failed before selecting a candidate");
        var originalResolve = _resolve;
        int resolutions = 0;
        _resolve = (uid, token) => {
            resolutions++;
            return groupReadFails ? originalResolve(uid, token)
                : Task.FromException<IWpPlayerData?>(failure);
        };
        if (groupReadFails) _readEditableGroup = _ => Task.FromException<WallpaperLoopGroup?>(failure);

        Assert.IsFalse(await _loop.NextAsync());

        Assert.AreEqual(groupReadFails ? 0 : 1, resolutions);
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.IsTrue(_loop.State.HasError);
        _context.Verify(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()), Times.Once);
        _context.Verify(host => host.NotifyChanged(failure), Times.Once);
        _readEditableGroup = null;
        _resolve = originalResolve;
        Assert.IsTrue(await _loop.NextAsync());
        Assert.AreEqual("second", _loop.State.WallpaperUid);
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.IsFalse(_loop.State.HasError);
    }

    [TestMethod]
    public async Task ScheduleChangeDuringFailedApply_StopsTheOldRetry_AndWaitsForTheNewDeadline() {
        await StartAsync();
        var resolved = new List<string>();
        var originalResolve = _resolve;
        _resolve = (uid, token) => {
            resolved.Add(uid);
            return originalResolve(uid, token);
        };
        var staleRetryStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                var request = await selection.PrepareAsync(token);
                if (request == null) { staleRetryStopped.TrySetResult(); return null; }
                _loop.SetInterval(20);
                return new WallpaperModeApplyResult(false, "first");
            });
        _clock.Advance(TimeSpan.FromSeconds(10));
        await staleRetryStopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await UntilAsync(() => _clock.ActiveTimers == 1);

        CollectionAssert.AreEqual(new[] { "second" }, resolved);
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsFalse(_loop.State.IsPaused);
        Assert.IsFalse(_loop.State.HasError);
        Assert.AreEqual(_clock.GetUtcNow().AddSeconds(20), _clock.NextDue);
        UseSuccessfulApply();
        _clock.Advance(TimeSpan.FromSeconds(19));
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await UntilAsync(() => _loop.State.WallpaperUid == "third" && _clock.ActiveTimers == 1);
        CollectionAssert.AreEqual(new[] { "second", "third" }, resolved);
        Assert.AreEqual(_clock.GetUtcNow().AddSeconds(20), _clock.NextDue);
    }

    [TestMethod]
    public async Task Retry_ReusesSelectionWithinOperation_ButNextCommandStartsFresh() {
        UseEditableGroup();
        int reads = 0;
        _readEditableGroup = _ => {
            reads++;
            return Task.FromResult(_latestGroup);
        };
        await StartAsync();
        _loop.SetPaused(true);
        reads = 0;
        var selections = new List<IWallpaperSelection>();
        _context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                selections.Add(selection);
                var request = await selection.PrepareAsync(token);
                Assert.IsNotNull(request);
                string uid = request.Value.Data.WallpaperUid;
                return new WallpaperModeApplyResult(uid != "second", uid == "second" ? "first" : uid);
            });

        Assert.IsTrue(await _loop.NextAsync());
        Assert.AreEqual("third", _loop.State.WallpaperUid);
        Assert.IsTrue(await _loop.NextAsync());

        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.HasCount(3, selections);
        Assert.AreSame(selections[0], selections[1]);
        Assert.AreNotSame(selections[1], selections[2]);
        Assert.AreEqual(2, reads, "Each command reads one group snapshot, including retries.");
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task FailedApply_TriesAnotherMember_WithoutPausingOrRecordingTheFailedItem(bool random, bool throws) {
        await StartAsync();
        _loop.SetPaused(true);
        await _loop.SetRandomAsync(random);
        var attempted = new List<string>();
        _context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                var request = await selection.PrepareAsync(token);
                if (request == null) return null;
                attempted.Add(request.Value.Data.WallpaperUid);
                if (attempted.Count == 1) {
                    if (throws) throw new IOException("Player startup failed");
                    return new WallpaperModeApplyResult(false, "first");
                }
                return new WallpaperModeApplyResult(true, request.Value.Data.WallpaperUid);
            });

        Assert.IsTrue(await _loop.NextAsync());

        Assert.HasCount(2, attempted);
        Assert.AreNotEqual(attempted[0], attempted[1]);
        Assert.AreEqual(attempted[1], _loop.State.WallpaperUid);
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.IsFalse(_loop.State.HasError);
        UseSuccessfulApply();
        await _loop.SetRandomAsync(true);
        Assert.IsTrue(await _loop.PreviousAsync());
        Assert.AreEqual("first", _loop.State.WallpaperUid, "A failed item must not become playback history.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ScheduledApplyFailure_SkipsToTheNextMember_AndRestartsOneFullInterval(bool throws) {
        await StartAsync();
        var attempted = new List<string>();
        _context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                var request = await selection.PrepareAsync(token);
                if (request == null) return null;
                attempted.Add(request.Value.Data.WallpaperUid);
                if (attempted.Count == 1) {
                    if (throws) throw new IOException("Player startup failed");
                    return new WallpaperModeApplyResult(false, string.Empty);
                }
                return new WallpaperModeApplyResult(true, request.Value.Data.WallpaperUid);
            });
        _clock.Advance(TimeSpan.FromSeconds(10));

        await UntilAsync(() => _loop.State.WallpaperUid == "third" && _clock.ActiveTimers == 1);

        CollectionAssert.AreEqual(new[] { "second", "third" }, attempted);
        Assert.IsFalse(_loop.State.IsPaused);
        Assert.IsFalse(_loop.State.HasError);
        Assert.AreEqual(_clock.GetUtcNow().AddSeconds(10), _clock.NextDue);
        _context.Verify(host => host.NotifyChanged(It.IsAny<Exception?>()), Times.Once);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task AllAppliesFail_EachMemberIsTriedOnce_ThenPausesAndAllowsManualRecovery(bool random, bool throws) {
        await StartAsync();
        _loop.SetPaused(true);
        await _loop.SetRandomAsync(random);
        var attempted = new List<string>();
        _context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                var request = await selection.PrepareAsync(token);
                if (request == null) return null;
                attempted.Add(request.Value.Data.WallpaperUid);
                if (throws) throw new IOException("Player startup failed");
                return new WallpaperModeApplyResult(false, string.Empty);
            });

        Assert.IsFalse(await _loop.NextAsync());

        CollectionAssert.AreEquivalent(new[] { "first", "second", "third" }, attempted);
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.IsTrue(_loop.State.HasError);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.HasCount(3, attempted);
        UseSuccessfulApply();
        Assert.IsTrue(await _loop.NextAsync());
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.IsFalse(_loop.State.HasError);
    }

    [TestMethod]
    public async Task CancellationAfterFailedApply_DoesNotTryAnotherMember() {
        await StartAsync();
        using var cancellation = new CancellationTokenSource();
        int attempts = 0;
        _context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                await selection.PrepareAsync(token);
                attempts++;
                cancellation.Cancel();
                return new WallpaperModeApplyResult(false, string.Empty);
            });

        await Assert.ThrowsAsync<OperationCanceledException>(() => _loop.NextAsync(cancellation.Token));

        Assert.AreEqual(1, attempts);
        Assert.IsFalse(_loop.State.HasError);
    }

    [TestMethod]
    public async Task GroupSaveDuringRetry_AppliesOnTheNextOperationOnly() {
        UseEditableGroup();
        await StartAsync();
        _loop.SetPaused(true);
        int attempts = 0;
        _context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                var request = await selection.PrepareAsync(token);
                if (request == null) return null;
                if (++attempts == 1) {
                    _latestGroup = _latestGroup! with { WallpaperUids = ["first"] };
                    return new WallpaperModeApplyResult(false, string.Empty);
                }
                return new WallpaperModeApplyResult(true, request.Value.Data.WallpaperUid);
            });

        Assert.IsTrue(await _loop.NextAsync());
        Assert.AreEqual("third", _loop.State.WallpaperUid);
        UseSuccessfulApply();
        Assert.IsTrue(await _loop.NextAsync());
        Assert.AreEqual("first", _loop.State.WallpaperUid);
    }

    [TestMethod]
    public async Task FailedPrevious_TriesOlderHistory_WithoutDrawingANewRandomMember() {
        await StartAsync();
        Assert.IsTrue(await _loop.NextAsync());
        Assert.IsTrue(await _loop.NextAsync());
        await _loop.SetRandomAsync(true);
        _loop.SetPaused(true);
        var attempted = new List<string>();
        _context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                var request = await selection.PrepareAsync(token);
                if (request == null) return null;
                attempted.Add(request.Value.Data.WallpaperUid);
                return new WallpaperModeApplyResult(attempted.Count > 1, attempted.Count > 1 ? request.Value.Data.WallpaperUid : "third");
            });

        Assert.IsTrue(await _loop.PreviousAsync());

        CollectionAssert.AreEqual(new[] { "second", "first" }, attempted);
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsFalse(_loop.State.CanGoPrevious);
    }

    [TestMethod]
    public async Task PartialApply_PreservesSuccessfulPlayers_WithoutTryingAnotherMember() {
        await StartAsync();
        _context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) =>
                new WallpaperModeApplyResult(false, (await selection.PrepareAsync(token))!.Value.Data.WallpaperUid));

        Assert.IsFalse(await _loop.NextAsync());

        Assert.AreEqual("second", _loop.State.WallpaperUid);
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.IsTrue(_loop.State.HasError);
        _context.Verify(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task PolicyPauseDuringFailedTimedApply_DoesNotApplyAnotherMember() {
        await StartAsync();
        int attempts = 0;
        _context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                var request = await selection.PrepareAsync(token);
                if (request == null) return null;
                attempts++;
                _context.SetupGet(host => host.IsPlaybackPaused).Returns(true);
                _context.Raise(host => host.PlaybackStateChanged += null, EventArgs.Empty);
                return new WallpaperModeApplyResult(false, "first");
            });
        _clock.Advance(TimeSpan.FromSeconds(10));

        await UntilAsync(() => _loop.State.IsPolicyPaused && _clock.ActiveTimers == 0);

        Assert.AreEqual(1, attempts);
        Assert.IsFalse(_loop.State.HasError);
        Assert.AreEqual("first", _loop.State.WallpaperUid);
    }

    [TestMethod]
    public async Task MissingMemberAndFailedApply_AreResolvedOnlyOnceInTheSamePass() {
        await StartAsync();
        _loop.SetPaused(true);
        var resolved = new List<string>();
        var resolve = _resolve;
        _resolve = (uid, token) => {
            resolved.Add(uid);
            return uid == "second" ? Task.FromResult<IWpPlayerData?>(null) : resolve(uid, token);
        };
        _context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                var request = await selection.PrepareAsync(token);
                if (request == null) return null;
                bool success = request.Value.Data.WallpaperUid == "first";
                return new WallpaperModeApplyResult(success, success ? "first" : string.Empty);
            });

        Assert.IsTrue(await _loop.NextAsync());

        CollectionAssert.AreEqual(new[] { "second", "third", "first" }, resolved);
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsFalse(_loop.State.HasError);
    }
}
