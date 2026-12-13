using Moq;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.UI.Test.T_WpSettings;

public partial class WallpaperLoopControlModelTests {
    [TestMethod]
    [DataRow(1, 1, 1)]
    [DataRow(45, 1, 45)]
    [DataRow(90, 1, 90)]
    [DataRow(300, 60, 5)]
    [DataRow(3600, 3600, 1)]
    [DataRow(5400, 60, 90)]
    [DataRow(86400, 3600, 24)]
    public void StoredSeconds_ChooseAnExactDisplayUnitWithoutChangingDuration(int seconds, int unit, int value) {
        _model.IntervalSeconds = seconds;
        Assert.AreEqual(unit, _model.IntervalUnitSeconds);
        Assert.AreEqual(value, _model.IntervalValue);
        Assert.AreEqual(seconds, _model.IntervalSeconds);
    }

    [TestMethod]
    public void ChangingUnit_PreservesTheEnteredNumberAndClampsTheTotalDuration() {
        _model.IntervalSeconds = 30;
        _model.SetIntervalUnit(60);
        Assert.AreEqual(30, _model.IntervalValue);
        Assert.AreEqual(1800, _model.IntervalSeconds);
        Assert.AreEqual(1440, _model.MaximumIntervalValue);
        _model.SetIntervalUnit(3600);
        Assert.AreEqual(24, _model.IntervalValue);
        Assert.AreEqual(86400, _model.IntervalSeconds);
        Assert.AreEqual(24, _model.MaximumIntervalValue);
        _model.SetIntervalUnit(1);
        Assert.AreEqual(24, _model.IntervalSeconds);
        Assert.AreEqual(86400, _model.MaximumIntervalValue);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(60)]
    [DataRow(3600)]
    public async Task PlayConvertsTheSelectedUnitToSeconds_WithoutChangingTheRpcContract(int unit) {
        await _model.LoadAsync(_monitor, CancellationToken.None);
        _model.SetIntervalUnit(unit);
        _model.SetIntervalValue(7);
        int expectedSeconds = 7 * unit;
        _client.Setup(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, expectedSeconds, false, It.IsAny<CancellationToken>()))
            .Returns(Success());
        Assert.IsTrue(await _model.PlayAsync(CancellationToken.None));
        _client.Verify(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, expectedSeconds, false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(60)]
    [DataRow(3600)]
    public void InputRemainsInRange_AndNonfiniteOrUnsupportedUnitsDoNotChangeIt(int unit) {
        _model.SetIntervalUnit(unit);
        _model.SetIntervalValue(double.MaxValue);
        Assert.AreEqual(86400, _model.IntervalSeconds);
        _model.SetIntervalValue(-100);
        Assert.AreEqual(unit, _model.IntervalSeconds);
        _model.SetIntervalValue(2.2);
        Assert.AreEqual(2 * unit, _model.IntervalSeconds);
        foreach (double value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            _model.SetIntervalValue(value);
        Assert.AreEqual(2 * unit, _model.IntervalSeconds);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _model.SetIntervalUnit(2));
        Assert.AreEqual(unit, _model.IntervalUnitSeconds);
        Assert.AreEqual(2 * unit, _model.IntervalSeconds);
    }

    [TestMethod]
    public async Task RefreshingTheSameDuration_PreservesTheUsersChosenUnit() {
        await _model.LoadAsync(_monitor, CancellationToken.None);
        _model.SetIntervalUnit(1);
        _model.SetIntervalValue(300);
        _state = new WallpaperLoopState { IsActive = true, GroupId = _first.Id, IntervalSeconds = 300 };
        await _model.RefreshAsync(CancellationToken.None);
        Assert.AreEqual(1, _model.IntervalUnitSeconds);
        Assert.AreEqual(300, _model.IntervalValue);
        _state = _state with { IntervalSeconds = 3600 };
        await _model.RefreshAsync(CancellationToken.None);
        Assert.AreEqual(3600, _model.IntervalUnitSeconds);
        Assert.AreEqual(1, _model.IntervalValue);
    }
}
