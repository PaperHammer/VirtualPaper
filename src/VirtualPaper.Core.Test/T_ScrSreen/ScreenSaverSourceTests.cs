using System.Text.Json;
using Google.Protobuf;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Common.Utils.Storage;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.ScreenSaver;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.DataAssistor;
using VirtualPaper.Factories;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services;
using VirtualPaper.Services.Interfaces;
using VirtualPaper.Utils.Interfcaes;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Cores.AppUpdate;

namespace VirtualPaper.Core.Test.T_ScrSreen;

[TestClass]
public class ScreenSaverSourceTests {
    [TestInitialize]
    public void Setup() {
        Directory.CreateDirectory(_root);
        _settings = new Settings { WallpaperDir = Path.Combine(_root, "user"), BuiltInWallpapersDir = Path.Combine(_root, "built-in"), WallpaperArrangement = WallpaperArrangement.Expand };
        _settingsService = new Mock<IUserSettingsService>();
        _settingsService.SetupGet(item => item.Settings).Returns(_settings);
        _store = new WallpaperLoopStore(Path.Combine(_root, "groups.json"));
        var library = new WallpaperLibraryResolver(_settingsService.Object);
        var modes = new WallpaperPlayModeFactory(new NormalModeFactory(), new LoopModeFactory(library, _store));
        _monitors.SetupGet(item => item.PrimaryMonitor).Returns(new VirtualPaper.Models.Cores.Monitor { Content = "primary" });
        _factory = new ScreenSaverPlaybackFactory(_settingsService.Object, _desktop.Object, library, modes, _monitors.Object);
    }
    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, true);

    [TestMethod]
    public void SourceSettings_RoundTripAndOldPayloadDefaults() {
        var old = JsonSerializer.Deserialize("{}", SettingsContext.Default.Settings)!;
        Assert.AreEqual(ScreenSaverSource.Desktop, old.ScreenSaverSource.Source);
        _settings.ScreenSaverSource = new() { Source = ScreenSaverSource.Group, GroupId = "group-id", WallpaperUid = "item-id", IntervalSeconds = 57, Random = true };
        var persisted = JsonSerializer.Deserialize(JsonSerializer.Serialize(_settings, SettingsContext.Default.Settings), SettingsContext.Default.Settings)!;
        Assert.AreEqual(_settings.ScreenSaverSource, persisted.ScreenSaverSource);
        var wire = DataAssist.SettingsToGrpc(_settings);
        var restored = DataAssist.GrpcToSettings(Grpc_SettingsData.Parser.ParseFrom(wire.ToByteArray()));
        Assert.AreEqual(_settings.ScreenSaverSource, restored.ScreenSaverSource);
        wire.ScreenSaverSource = null;
        Assert.AreEqual(new ScreenSaverSourceOptions(), DataAssist.GrpcToSettings(wire).ScreenSaverSource);
        _settings.ScreenSaverSource = new() { Source = (ScreenSaverSource)999, IntervalSeconds = -1 };
        Assert.AreEqual(new ScreenSaverSourceOptions(), _settings.ScreenSaverSource);
    }

    [TestMethod]
    [DataRow(FileType.FImage, RuntimeType.RImage)]
    [DataRow(FileType.FGif, RuntimeType.RImage)]
    [DataRow(FileType.FVideo, RuntimeType.RVideo)]
    [DataRow(FileType.FWebZip, RuntimeType.RWeb)]
    public async Task SelectedWallpaper_UsesUidInEitherLibraryWithoutDesktopOrWrites(FileType type, RuntimeType expected) {
        var data = await AddAsync("uid", type);
        _settings.ScreenSaverSource = new() { Source = ScreenSaverSource.Wallpaper, WallpaperUid = "uid" };
        string metadata = Path.Combine(data.FolderPath, Constants.Field.WpBasicDataFileName);
        byte[] original = File.ReadAllBytes(metadata);
        using var mode = await _factory.CreateAsync(default);
        Assert.IsNotNull(mode);
        var selected = await mode.GetWallpaperAsync();
        Assert.AreEqual(data.FilePath, selected.Data.FilePath);
        Assert.AreEqual(expected, selected.Data.RType);
        _desktop.Verify(item => item.GetPrimaryWpFilePathRType(), Times.Never);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(metadata));
        Assert.AreEqual(WallpaperArrangement.Expand, _settings.WallpaperArrangement);
        Assert.HasCount(2, Directory.GetFiles(data.FolderPath));
    }

    [TestMethod]
    public async Task GroupSource_UsesSavedOptionsAndSkipsMissingAndDisabledMembers() {
        await AddAsync("disabled"); await AddAsync("playable");
        var group = new WallpaperLoopGroup { Name = "Saved group", WallpaperUids = ["missing", "disabled", "playable"], DisabledWallpaperUids = ["disabled"] };
        await _store.SaveAsync([group]);
        byte[] original = File.ReadAllBytes(Path.Combine(_root, "groups.json"));
        _settings.ScreenSaverSource = new() { Source = ScreenSaverSource.Group, GroupId = group.Id, IntervalSeconds = 21, Random = true };
        using var mode = await _factory.CreateAsync(default);
        Assert.IsInstanceOfType<LoopMode>(mode);
        Assert.AreEqual("playable", (await mode.GetWallpaperAsync()).Data.WallpaperUid);
        Assert.AreEqual(21, ((IWallpaperLoopMode)mode).State.IntervalSeconds);
        Assert.IsTrue(((IWallpaperLoopMode)mode).State.IsRandom);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(Path.Combine(_root, "groups.json")));
        Assert.AreEqual(WallpaperArrangement.Expand, _settings.WallpaperArrangement);
        _desktop.Verify(item => item.GetPrimaryWpFilePathRType(), Times.Never);
    }

    [TestMethod]
    public async Task MissingSelection_DoesNotFallBackToDesktopOrChangeConfiguration() {
        _settings.ScreenSaverSource = new() { Source = ScreenSaverSource.Wallpaper, WallpaperUid = "lost" };
        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => _factory.CreateAsync(default));
        Assert.AreEqual("lost", _settings.ScreenSaverSource.WallpaperUid);
        _desktop.Verify(item => item.GetPrimaryWpFilePathRType(), Times.Never);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per, "primary")]
    [DataRow(WallpaperArrangement.Duplicate, "Duplicate")]
    [DataRow(WallpaperArrangement.Expand, "Expand")]
    public async Task PlaybackData_ReadsSavedTargetEffectsAndRelativePaths_WithoutChangingFilesOrCandidate(
        WallpaperArrangement arrangement, string content) {
        var basic = await AddAsync("configured");
        _settings.WallpaperArrangement = arrangement;
        string effect = Path.Combine(basic.FolderPath, "saved-effect.json");
        await File.WriteAllTextAsync(effect, """{"Brightness":{"Type":"Slider","Value":0.75}}""");
        new WpRuntimeData { FolderPath = basic.FolderPath, MonitorContent = content, RType = RuntimeType.RImage, WpEffectFilePathUsing = effect }.Save();
        var before = Directory.GetFiles(basic.FolderPath, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        var candidate = new WpPlayerData { WallpaperUid = basic.WallpaperUid, FolderPath = basic.FolderPath, FilePath = basic.FilePath, RType = RuntimeType.RImage };
        var actual = await _factory.LoadPlaybackDataAsync(candidate, default);
        Assert.AreEqual(effect, actual.WpEffectFilePathUsing);
        Assert.AreEqual(candidate.FilePath, actual.FilePath);
        Assert.AreEqual(string.Empty, candidate.WpEffectFilePathUsing);
        Assert.HasCount(before.Count, Directory.GetFiles(basic.FolderPath, "*", SearchOption.AllDirectories));
        foreach (var (path, bytes) in before) CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
        _settingsService.Verify(item => item.Save<List<IWallpaperLayout>>(), Times.Never);
    }

    [TestMethod]
    public async Task PlaybackData_KeepsDesktopConfiguration_AndDoesNotBorrowAnotherMonitorsEffects() {
        var basic = await AddAsync("desktop");
        _settings.WallpaperArrangement = WallpaperArrangement.Per;
        var candidate = new WpPlayerData { FolderPath = basic.FolderPath, RType = RuntimeType.RImage, WpEffectFilePathUsing = "active-effect.json" };
        Assert.AreSame(candidate, await _factory.LoadPlaybackDataAsync(candidate, default));
        new WpRuntimeData { FolderPath = basic.FolderPath, MonitorContent = "secondary", RType = RuntimeType.RImage, WpEffectFilePathUsing = "secondary.json" }.Save();
        candidate.WpEffectFilePathUsing = "";
        Assert.AreSame(candidate, await _factory.LoadPlaybackDataAsync(candidate, default));
        Assert.AreEqual("", candidate.WpEffectFilePathUsing);
    }

    [TestMethod]
    public async Task SelectedScreen_ReadsItsSavedEffects_AndTemporarilyFallsBackOnDisconnect() {
        var basic = await AddAsync("screen-effects");
        _settings.WallpaperArrangement = WallpaperArrangement.Per;
        _settings.ScreenSaverDisplay = new() { Mode = VirtualPaper.Common.Runtime.ScreenSaver.ScreenSaverDisplayMode.Selected, MonitorDeviceId = "side" };
        var primary = new VirtualPaper.Models.Cores.Monitor { DeviceId = "main", Content = "1", IsPrimary = true };
        var side = new VirtualPaper.Models.Cores.Monitor { DeviceId = "side", Content = "2" };
        var connected = new System.Collections.ObjectModel.ObservableCollection<VirtualPaper.Models.Cores.Monitor> { primary, side };
        _monitors.SetupGet(item => item.Monitors).Returns(connected);
        _monitors.SetupGet(item => item.PrimaryMonitor).Returns(primary);
        foreach (var monitor in connected) {
            string effect = Path.Combine(basic.FolderPath, monitor.DeviceId + ".json");
            await File.WriteAllTextAsync(effect, "{}");
            new WpRuntimeData { FolderPath = basic.FolderPath, MonitorContent = monitor.Content, RType = RuntimeType.RImage, WpEffectFilePathUsing = effect }.Save();
        }
        var candidate = new WpPlayerData { FolderPath = basic.FolderPath, RType = RuntimeType.RImage };
        Assert.EndsWith("side.json", (await _factory.LoadPlaybackDataAsync(candidate, default)).WpEffectFilePathUsing);
        connected.Remove(side);
        Assert.EndsWith("main.json", (await _factory.LoadPlaybackDataAsync(candidate, default)).WpEffectFilePathUsing);
        Assert.AreEqual("side", _settings.ScreenSaverDisplay.MonitorDeviceId);
        connected.Add(side);
        Assert.EndsWith("side.json", (await _factory.LoadPlaybackDataAsync(candidate, default)).WpEffectFilePathUsing);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PlaybackData_InvalidRuntimeUsesDefaults_AndCancellationIsNotSwallowed(bool mismatchedType) {
        var basic = await AddAsync("invalid-runtime");
        string directory = Path.Combine(basic.FolderPath, "Expand", "RImage");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, Constants.Field.WpRuntimeDataFileName);
        await File.WriteAllTextAsync(path, mismatchedType ? """{"RType":3,"MonitorContent":"another-target"}""" : "broken");
        var candidate = new WpPlayerData { FolderPath = basic.FolderPath, RType = RuntimeType.RImage };
        Assert.AreSame(candidate, await _factory.LoadPlaybackDataAsync(candidate, default));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => _factory.LoadPlaybackDataAsync(candidate, cancellation.Token));
    }

    [TestMethod]
    public async Task IndependentLoop_ReusesTimerAndRefreshesGroupOnNextSelection() {
        var items = new Dictionary<string, IWpPlayerData>();
        foreach (string uid in new[] { "a", "b", "c" }) {
            var basic = await AddAsync(uid);
            items[uid] = new WpPlayerData { WallpaperUid = uid, FilePath = basic.FilePath, RType = RuntimeType.RImage };
        }
        var group = new WallpaperLoopGroup { Name = "Loop", WallpaperUids = ["a", "b"] };
        var source = new Mock<IWallpaperLoopSource>();
        source.Setup(item => item.GetGroupAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => group);
        source.Setup(item => item.ResolveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string uid, CancellationToken _) => items.GetValueOrDefault(uid));
        var clock = new ManualTimeProvider();
        using var loop = new LoopMode(group, source.Object, clock);
        loop.SetInterval(2);
        using var lifetime = new CancellationTokenSource();
        var player = new TestPlayer(lifetime);
        Task running = new ScreenSaverPlaybackSession(loop, player).RunAsync(lifetime.Token);
        try {
            await UntilAsync(() => clock.ActiveTimers == 1);
            Assert.AreEqual("a", player.Items.Last());
            group = group with { WallpaperUids = ["c"] };
            clock.Advance(TimeSpan.FromSeconds(2));
            await UntilAsync(() => loop.State.WallpaperUid == "c");
            Assert.AreEqual("c", loop.State.WallpaperUid);
            Assert.IsFalse(loop.State.IsPolicyPaused);
        }
        finally { lifetime.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.AreEqual(0, clock.ActiveTimers);
        Assert.IsTrue(player.Closed);
    }

    [TestMethod]
    public async Task FailedContent_IsSkipped_AndAnExhaustedRunningGroupCloses() {
        var items = new Dictionary<string, IWpPlayerData>();
        foreach (string uid in new[] { "a", "b" }) {
            var basic = await AddAsync(uid);
            items[uid] = new WpPlayerData { WallpaperUid = uid, FilePath = basic.FilePath, RType = RuntimeType.RImage };
        }
        var group = new WallpaperLoopGroup { Name = "Loop", WallpaperUids = ["a", "b"] };
        var source = new Mock<IWallpaperLoopSource>();
        source.Setup(item => item.GetGroupAsync(It.IsAny<CancellationToken>())).ReturnsAsync(group);
        source.Setup(item => item.ResolveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string uid, CancellationToken _) => items.GetValueOrDefault(uid));
        var clock = new ManualTimeProvider();
        using var loop = new LoopMode(group, source.Object, clock);
        loop.SetInterval(2);
        using var lifetime = new CancellationTokenSource();
        var player = new TestPlayer(lifetime) { FailA = true };
        Task running = new ScreenSaverPlaybackSession(loop, player).RunAsync(lifetime.Token);
        try {
            await UntilAsync(() => clock.ActiveTimers == 1);
            CollectionAssert.AreEqual(new[] { "a", "b" }, player.Items.ToArray());
            player.FailAll = true;
            clock.Advance(TimeSpan.FromSeconds(2));
            await running.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(player.Closed);
            Assert.AreEqual(0, clock.ActiveTimers);
            Assert.IsFalse(loop.State.IsActive);
        }
        finally { lifetime.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    private sealed class TestPlayer(CancellationTokenSource lifetime) : IScreenSaverPlayer {
        public System.Collections.Concurrent.ConcurrentQueue<string> Items { get; } = new();
        public bool FailA, FailAll, Closed;
        public Task<bool> ShowAsync(IWpPlayerData data, CancellationToken token) {
            token.ThrowIfCancellationRequested(); Items.Enqueue(data.WallpaperUid);
            return Task.FromResult(!FailAll && !(FailA && data.WallpaperUid == "a"));
        }
        public void Close() { Closed = true; lifetime.Cancel(); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Controller_RetriesFailedInitialContent_ThroughIpcWithoutRelaunchingOrChangingDesktop(bool isPreview) {
        await AddAsync("a");
        var basic = await AddAsync("b");
        string effect = Path.Combine(basic.FolderPath, "saved-effect.json");
        await File.WriteAllTextAsync(effect, "{}");
        new WpRuntimeData { FolderPath = basic.FolderPath, MonitorContent = "Expand", RType = RuntimeType.RImage, WpEffectFilePathUsing = effect }.Save();
        var group = new WallpaperLoopGroup { Name = "Test", WallpaperUids = ["a", "b"] };
        await _store.SaveAsync([group]);
        _settings.ScreenSaverSource = new() { Source = ScreenSaverSource.Group, GroupId = group.Id };
        _settings.IsScreenSaverOn = true;
        var timer = new Mock<IDispatcherTimer>();
        EventHandler? tick = null;
        timer.SetupAdd(item => item.Tick += It.IsAny<EventHandler>()).Callback<EventHandler>(handler => tick += handler);
        timer.SetupRemove(item => item.Tick -= It.IsAny<EventHandler>()).Callback<EventHandler>(handler => tick -= handler);
        var native = new Mock<INativeService>();
        native.Setup(item => item.GetProcessNameById(It.IsAny<int>())).Returns("explorer");
        var available = VirtualPaper.Common.Utils.PInvoke.Native.QUERY_USER_NOTIFICATION_STATE.QUNS_ACCEPTS_NOTIFICATIONS;
        native.Setup(item => item.SHQueryUserNotificationState(out available)).Returns(0);
        native.Setup(item => item.GetForegroundWindow()).Returns(new nint(1));
        int foregroundProcessId = 123;
        native.Setup(item => item.GetWindowThreadProcessId(It.IsAny<nint>(), out foregroundProcessId)).Returns(1);
        var launcher = new Mock<IProcessLauncher>();
        var applied = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var effectPaths = new System.Collections.Concurrent.ConcurrentQueue<string?>();
        launcher.Setup(item => item.BeginOutputReadLine()).Callback(() => {
            // 屏保已启动时系统可能报告“屏保正在显示”，后续素材重试不应再应用自动启动限制
            var showing = VirtualPaper.Common.Utils.PInvoke.Native.QUERY_USER_NOTIFICATION_STATE.QUNS_NOT_PRESENT;
            native.Setup(item => item.SHQueryUserNotificationState(out showing)).Returns(0);
            launcher.Raise(item => item.OutputDataReceived += null,
                new ProcessOutputEventArgs(JsonSerializer.Serialize(new VirtualPaperMessageWallpaperLoaded { Success = false }, IpcMessageContext.Default.IpcMessage)));
        });
        launcher.Setup(item => item.WriteStdin(It.IsAny<string>())).Callback<string>(json => {
            if (JsonSerializer.Deserialize(json, IpcMessageContext.Default.IpcMessage) is not VirtualPaperUpdateCmd update) return;
            var args = JsonSerializer.Deserialize(update.Args!, VirtualPaper.Common.Runtime.PlayerWeb.StartArgsWebContext.Default.StartArgsWeb)!;
            applied.Enqueue(args.FilePath!);
            effectPaths.Enqueue(args.WpEffectFilePathUsing);
            launcher.Raise(item => item.OutputDataReceived += null, new ProcessOutputEventArgs(JsonSerializer.Serialize(
                new VirtualPaperMessageWallpaperLoaded { RequestId = update.RequestId, Success = true }, IpcMessageContext.Default.IpcMessage)));
        });
        using var environment = new ScreenSaverEnvironment();
        var time = new VirtualPaper.Core.Test.Infrastructure.ManualTimeProvider();
        var jobs = new Mock<IJobService>();
        jobs.Setup(item => item.AddProcess(It.IsAny<int>(), PluginName.ScrSaver)).Returns(true);
        using var controller = new ScrControl(_settingsService.Object, new Mock<IRawInputMsg>().Object, timer.Object,
            native.Object, launcher.Object, jobs.Object, _factory, _monitors.Object, environment, time);
        var changes = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        controller.RunningChanged += (_, _) => changes.Enqueue(controller.IsRunning);
        Task<bool>? preview = null;
        if (isPreview) preview = controller.PreviewAsync();
        else {
            await controller.StartAsync();
            time.Advance(TimeSpan.FromMinutes(_settings.WaitingTime));
            tick?.Invoke(timer.Object, EventArgs.Empty);
        }
        try {
            await UntilAsync(() => controller.IsRunning);
            if (preview != null) Assert.IsTrue(await preview.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.EndsWith(Path.Combine("folder-b", "media.bin"), applied.First());
            Assert.AreEqual(effect, effectPaths.First());
            CollectionAssert.AreEqual(new[] { true }, changes.ToArray());
            launcher.Verify(item => item.Launch(It.IsAny<System.Diagnostics.ProcessStartInfo>()), Times.Once);
            native.Verify(item => item.SHQueryUserNotificationState(out It.Ref<VirtualPaper.Common.Utils.PInvoke.Native.QUERY_USER_NOTIFICATION_STATE>.IsAny),
                isPreview ? Times.Never() : Times.Exactly(2));
            Assert.AreEqual(WallpaperArrangement.Expand, _settings.WallpaperArrangement);
            _desktop.Verify(item => item.GetPrimaryWpFilePathRType(), Times.Never);
            _settingsService.Verify(item => item.Save<List<IWallpaperLayout>>(), Times.Never);
        }
        finally { controller.Stop(); launcher.Raise(item => item.Exited += null, EventArgs.Empty); }
    }
    private static async Task UntilAsync(Func<bool> condition) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(5, timeout.Token);
    }
    private async Task<WpBasicData> AddAsync(string uid, FileType type = FileType.FImage) {
        string folder = Path.Combine(_settings.BuiltInWallpapersDir, "folder-" + uid);
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "media.bin");
        await File.WriteAllTextAsync(file, "media");
        var basic = new WpBasicData { WallpaperUid = uid, FolderPath = folder, FilePath = file, FType = type, AppInfo = new() { AppName = "Virtual Paper", AppVersion = "0.6.2.0" } };
        await basic.SaveMetadataAsync(); return basic;
    }
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vp-screen-source-" + Guid.NewGuid().ToString("N"));
    private Settings _settings = null!;
    private Mock<IUserSettingsService> _settingsService = null!;
    private readonly Mock<IWallpaperControl> _desktop = new();
    private WallpaperLoopStore _store = null!;
    private readonly Mock<IMonitorManager> _monitors = new();
    private ScreenSaverPlaybackFactory _factory = null!;
}
