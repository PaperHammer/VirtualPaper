using VirtualPaper.IntelligentPanel.Services;

namespace VirtualPaper.UI.Test.T_Intelligent;

[TestClass]
public class TaskTimingTests {
    [TestMethod]
    public void FirstTask_RemainsUnknownUntilProgress_AndStopsWithExactElapsed() {
        var clock = new ManualClock(); var timing = new TaskTiming(clock, new());
        Assert.IsFalse(timing.Snapshot().Started);
        clock.Advance(100);
        timing.Start(null); // 排队中的 100 秒不计入处理时间
        clock.Advance(2);
        Assert.AreEqual(TimeSpan.FromSeconds(2), timing.Snapshot().Elapsed);
        Assert.IsNull(timing.Snapshot().Remaining);
        timing.Stop(true);
        clock.Advance(40);
        Assert.AreEqual(TimeSpan.FromSeconds(2), timing.Snapshot().Elapsed);
        Assert.IsNull(timing.Snapshot().Remaining);
    }

    [TestMethod]
    public void ProgressEstimate_ExcludesModelLoadFromThroughput_AndCountsDown() {
        var clock = new ManualClock(); var timing = new TaskTiming(clock, new());
        timing.Start(null); clock.Advance(30);
        timing.BeginProgress(); clock.Advance(10); timing.ReportProgress(25);
        Assert.AreEqual(TimeSpan.FromSeconds(40), timing.Snapshot().Elapsed);
        Assert.IsNull(timing.Snapshot().Remaining, "The cold first frame is only a measurement baseline.");
        clock.Advance(10); timing.ReportProgress(50);
        Assert.AreEqual(TimeSpan.FromSeconds(20), timing.Snapshot().Remaining);
        clock.Advance(3);
        Assert.AreEqual(TimeSpan.FromSeconds(17), timing.Snapshot().Remaining);
        timing.Stop(true); clock.Advance(100);
        Assert.AreEqual(TimeSpan.FromSeconds(53), timing.Snapshot().Elapsed);
        timing.ReportProgress(90); // 完成后迟到的进度不能重新开启估算
        Assert.IsNull(timing.Snapshot().Remaining);
    }

    [TestMethod]
    public void RetriedProgress_DiscardsPreviousRate_AndCanEstimateAgain() {
        var clock = new ManualClock(); var timing = new TaskTiming(clock, new());
        timing.Start(null); clock.Advance(4); timing.ReportProgress(40);
        Assert.IsNull(timing.Snapshot().Remaining);
        clock.Advance(1); timing.ReportProgress(50);
        Assert.AreEqual(TimeSpan.FromSeconds(5), timing.Snapshot().Remaining);
        clock.Advance(1); timing.ReportProgress(5);
        Assert.IsNull(timing.Snapshot().Remaining);
        clock.Advance(1); timing.ReportProgress(10);
        Assert.AreEqual(TimeSpan.FromSeconds(18), timing.Snapshot().Remaining);
        clock.Advance(30);
        Assert.IsNull(timing.Snapshot().Remaining, "An expired prediction must not stay at zero seconds.");
    }

    [TestMethod]
    public void SlowFirstFrame_DoesNotExtrapolateColdStartupAcrossTheWholeVideo() {
        var clock = new ManualClock(); var timing = new TaskTiming(clock, new());
        timing.Start(null); timing.BeginProgress();
        clock.Advance(19); timing.ReportProgress(1);
        Assert.IsNull(timing.Snapshot().Remaining);
        clock.Advance(1); timing.ReportProgress(2);
        Assert.AreEqual(TimeSpan.FromSeconds(98), timing.Snapshot().Remaining);
        Assert.AreEqual(TimeSpan.FromSeconds(20), timing.Snapshot().Elapsed);
    }

    [TestMethod]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    [DataRow(-1d)]
    [DataRow(101d)]
    public void InvalidProgress_DoesNotProduceAPrediction(double percent) {
        var clock = new ManualClock(); var timing = new TaskTiming(clock, new());
        timing.Start(null); clock.Advance(2); timing.ReportProgress(percent);
        Assert.IsNull(timing.Snapshot().Remaining);
        Assert.AreEqual(TimeSpan.FromSeconds(2), timing.Snapshot().Elapsed);
    }

    [TestMethod]
    public void History_UsesOnlySuccessfulComparableTasks_AndIsBounded() {
        var clock = new ManualClock(); var history = new TaskTimeHistory(capacity: 2);
        var timing = new TaskTiming(clock, history);
        var image = Key(1); var gpu = image with { UseGpu = true };
        timing.Start(image); clock.Advance(10); timing.Stop(false);
        Assert.IsNull(history.GetSeconds(image));
        timing.Start(image); clock.Advance(10); timing.Stop(true);
        timing.Stop(true); // 重复完成不能重复采样
        Assert.AreEqual(10d, history.GetSeconds(image));
        timing.Start(image);
        Assert.AreEqual(TimeSpan.FromSeconds(10), timing.Snapshot().Remaining);
        clock.Advance(2);
        Assert.AreEqual(TimeSpan.FromSeconds(8), timing.Snapshot().Remaining);
        timing.Stop(false);
        timing.Start(gpu);
        Assert.IsNull(timing.Snapshot().Remaining);
        timing.Stop(false);
        history.Record(gpu, TimeSpan.FromSeconds(4));
        history.Record(Key(2), TimeSpan.FromSeconds(3));
        Assert.IsNull(history.GetSeconds(image));
        Assert.AreEqual(4d, history.GetSeconds(gpu));
    }

    [TestMethod]
    public void DuplicateStart_DoesNotResetElapsed_AndCompletedProgressIsNotCompletion() {
        var clock = new ManualClock(); var timing = new TaskTiming(clock, new());
        timing.Start(null); clock.Advance(2); timing.Start(null);
        timing.ReportProgress(100);
        Assert.AreEqual(TimeSpan.FromSeconds(2), timing.Snapshot().Elapsed);
        Assert.IsNull(timing.Snapshot().Remaining);
        clock.Advance(3); timing.Stop(true);
        Assert.AreEqual(TimeSpan.FromSeconds(5), timing.Snapshot().Elapsed);
    }

    private static TaskTimingKey Key(uint width) => new("Image", false, width, 10, width * 2, 20);
    private sealed class ManualClock : TimeProvider {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(double seconds) => _timestamp += TimeSpan.FromSeconds(seconds).Ticks;
        private long _timestamp;
    }
}
