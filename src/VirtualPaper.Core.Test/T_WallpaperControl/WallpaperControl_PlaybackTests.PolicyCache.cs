using System.Collections.ObjectModel;
using System.Reflection;
using Moq;
using VirtualPaper.Cores.WpControl;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_PlaybackTests {
    [TestMethod]
    public void PolicyCache_RetainsOnlyConnectedMonitorIds_EvenWithoutPlayers() {
        _players.Clear();
        PublishPlayers();
        var cache = (IDictionary<string, bool>)typeof(WallpaperControl)
            .GetField("_playbackPausedByMonitor", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_control)!;
        for (int index = 0; index < 20; index++) {
            string id = "connected-" + index;
            _monitors.SetupGet(manager => manager.Monitors).Returns(new ObservableCollection<VirtualPaper.Models.Cores.Monitor>([
                new VirtualPaper.Models.Cores.Monitor { DeviceId = id }
            ]));
            _control.ApplyPlaybackStates([new(id, IsPaused: true)]);
            Assert.HasCount(1, cache);
            Assert.AreEqual(id, cache.Keys.Single());
        }
        _monitors.SetupGet(manager => manager.Monitors).Returns(new ObservableCollection<VirtualPaper.Models.Cores.Monitor>([]));
        _control.ApplyPlaybackStates([new(null, IsMuted: true)]);
        Assert.IsEmpty(cache);
    }
}
