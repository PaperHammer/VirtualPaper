using VirtualPaper.Utils.Input;

namespace VirtualPaper.Core.Test.T_Input;

[TestClass]
public class InputActivityDetectorTests {
    [TestMethod]
    public void BoundedJitter_DoesNotAccumulateTravelDistance() {
        var detector = new InputActivityDetector();
        detector.Reset((0, 0));
        for (int i = 0; i < 1000; i++) Assert.IsFalse(detector.TryAcceptMouseMove(i % 3 - 1, i % 5 - 2));
        Assert.IsTrue(detector.TryAcceptMouseMove(4, 0));
        Assert.IsFalse(detector.TryAcceptMouseMove(5, 1));
    }

    [TestMethod]
    [DataRow(1, 0)]
    [DataRow(0, -1)]
    public void SlowMovement_AccumulatesAgainstLastAcceptedPosition(int xStep, int yStep) {
        var detector = new InputActivityDetector();
        detector.Reset((0, 0));
        for (int i = 1; i < 4; i++) Assert.IsFalse(detector.TryAcceptMouseMove(i * xStep, i * yStep));
        Assert.IsTrue(detector.TryAcceptMouseMove(4 * xStep, 4 * yStep));
        Assert.IsFalse(detector.TryAcceptMouseMove(5 * xStep, 5 * yStep));
        Assert.IsTrue(detector.TryAcceptMouseMove(8 * xStep, 8 * yStep));
    }

    [TestMethod]
    public void Reset_UsesNewPositionInsteadOfThePreviousCycle() {
        var detector = new InputActivityDetector();
        detector.Reset((0, 0));
        Assert.IsTrue(detector.TryAcceptMouseMove(20, 30));
        detector.Reset((100, 200));
        Assert.IsFalse(detector.TryAcceptMouseMove(101, 201));
        Assert.IsTrue(detector.TryAcceptMouseMove(104, 200));
    }

    [TestMethod]
    public void UnknownBaseline_AcceptsFirstMovement_ThenFiltersAgainstIt() {
        var detector = new InputActivityDetector();
        detector.Reset((100, 200));
        detector.Reset(null);
        Assert.IsTrue(detector.TryAcceptMouseMove(1, 1));
        Assert.IsFalse(detector.TryAcceptMouseMove(2, 2));
    }

    [TestMethod]
    public void ExtremeCoordinates_DoNotOverflow() {
        var detector = new InputActivityDetector();
        detector.Reset((int.MinValue, int.MaxValue));
        Assert.IsTrue(detector.TryAcceptMouseMove(int.MaxValue, int.MinValue));
        Assert.IsFalse(detector.TryAcceptMouseMove(int.MaxValue - 1, int.MinValue + 1));
    }

    [TestMethod]
    public void ConfiguredThreshold_IsUsedForBothAxes() {
        var detector = new InputActivityDetector(8);
        detector.Reset((0, 0));
        Assert.IsFalse(detector.TryAcceptMouseMove(7, -7));
        Assert.IsTrue(detector.TryAcceptMouseMove(0, -8));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public void InvalidThreshold_IsRejected(int threshold) {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new InputActivityDetector(threshold));
    }
}
