using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows.Automation;
using Google.Protobuf.WellKnownTypes;
using GrpcDotNetNamedPipes;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Grpc.Service.MonitorManager;
using VirtualPaper.Grpc.Service.WallpaperControl;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class WallpaperLoopControlTests {
    public static async Task RunAsync(UiTestContext context) {
        string firstPath = Path.Combine(context.Root, "loop-first.png");
        string secondPath = Path.Combine(context.Root, "loop-second.png");
        WallpaperLibraryTests.WriteImage(firstPath);
        WallpaperLibraryTests.WriteImage(secondPath, 192, 128);
        await using var session = new AppProcessSession();
        await session.StartAsync();
        var first = await WallpaperFixture.ImportAsync(session, firstPath);
        var channel = new NamedPipeChannel(".", Constants.CoreField.GrpcPipeServerName);
        var control = new Grpc_WallpaperControlService.Grpc_WallpaperControlServiceClient(channel);
        var second = await control.CreateMetadataBasicAsync(new() { FilePath = secondPath, FType = (Grpc_FileType)FileType.FImage });
        var monitors = await new Grpc_MonitorManagerService.Grpc_MonitorManagerServiceClient(channel).GetMonitorsAsync(new Empty());
        var store = new WallpaperLoopStore();
        var original = await store.LoadAsync();
        var group = new WallpaperLoopGroup { Name = "UI loop control fixture", WallpaperUids = [first.Data.WallpaperUid, second.WallpaperUid] };
        await store.SaveAsync([.. original, group]);
        // Fixture writes occur outside the manager; use the same save notification as production UI.
        await control.RefreshWallpaperLoopGroupsAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(10));
        byte[] storedHash = SHA256.HashData(await File.ReadAllBytesAsync(Constants.CommonPaths.WallpaperLoopsPath));
        var ui = first.Ui;
        var root = first.Root;
        string targetId = string.Empty;
        try {
            await OpenControlsAsync();
            await AppProcessSession.WaitAsync(() => Task.Run(() => {
                var numberBox = ApplicationUi.Find(root, "Library.LoopInterval");
                // Compare the input surface, excluding the NumberBox's header.
                // Native peers include different borders; both vertical centres must share the row.
                var value = numberBox.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)).Current.BoundingRectangle;
                var unit = ApplicationUi.Find(root, "Library.LoopIntervalUnit").Current.BoundingRectangle;
                context.Evidence["IntervalRowBounds"] = new { Value = value.ToString(), Unit = unit.ToString() };
                double valueCenter = value.Top + value.Height / 2, unitCenter = unit.Top + unit.Height / 2;
                return value.Width > 0 && unit.Width > 0 && unit.Left >= numberBox.Current.BoundingRectangle.Right
                    && unit.Top <= valueCenter && valueCenter <= unit.Bottom
                    && value.Top <= unitCenter && unitCenter <= value.Bottom;
            }), "Lay out the interval value and unit on one row");
            await Task.Run(() => {
                ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "Library.LoopGroup"), original.Count, original.Count + 1);
                var unitPicker = ApplicationUi.Find(root, "Library.LoopIntervalUnit");
                Check(ApplicationUi.SelectedLabel(unitPicker) == "Minutes", "The default interval did not display in minutes");
                ApplicationUi.SelectComboIndex(unitPicker, 2, 3);
                Check(ApplicationUi.SelectedLabel(unitPicker) == "Hours", "The hour unit could not be selected");
                ApplicationUi.SelectComboIndex(unitPicker, 1, 3);
                ApplicationUi.SelectComboIndex(unitPicker, 0, 3);
                ApplicationUi.SetText(ApplicationUi.Find(root, "Library.LoopInterval"), "1");
                ApplicationUi.Find(root, "Library.LoopPlay").SetFocus();
                ApplicationUi.Invoke(ApplicationUi.Find(root, "Library.LoopPlay"));
            });
            Grpc_WallpaperLoopState? started = null;
            await AppProcessSession.WaitAsync(async () => {
                foreach (var monitor in monitors.Monitors) {
                    var state = await control.GetWallpaperLoopStateAsync(new() { MonitorId = monitor.DeviceId });
                    if (state.IsActive && state.GroupId == group.Id) { targetId = monitor.DeviceId; started = state; return true; }
                }
                return false;
            }, "Loop started through the production float");
            Check(started!.IntervalSeconds == 1, "The float did not commit its selected switching interval");
            await Task.Run(() => Check(!ApplicationUi.Find(root, "Library.LoopIntervalUnit", enabled: false).Current.IsEnabled,
                "A running slideshow left its interval unit editable"));
            await WaitStateAsync(state => state.WallpaperUid != started.WallpaperUid, "Timed sequential switch");
            await InvokeAsync("Library.LoopPlay");
            var paused = await WaitStateAsync(state => state.IsPaused, "Pause loop through the float");
            var quiet = Stopwatch.StartNew();
            while (quiet.Elapsed < TimeSpan.FromMilliseconds(2200)) {
                var state = await ReadStateAsync();
                Check(state.IsPaused && state.WallpaperUid == paused.WallpaperUid, "Paused loop changed its wallpaper");
                await Task.Delay(100);
            }
            await InvokeAsync("Library.LoopNext");
            var next = await WaitStateAsync(state => state.IsPaused && state.WallpaperUid != paused.WallpaperUid, "Manual next while paused");
            Check(group.WallpaperUids.Contains(next.WallpaperUid), "Manual next selected a wallpaper outside the group");
            await InvokeAsync("Library.LoopPrevious");
            await WaitStateAsync(state => state.IsPaused && state.WallpaperUid == paused.WallpaperUid, "Sequential previous through the float");
            await InvokeAsync("Library.LoopNext");
            await WaitStateAsync(state => state.IsPaused && state.WallpaperUid == next.WallpaperUid, "Return to the next wallpaper");
            await AppProcessSession.WaitAsync(() => Task.Run(() => ApplicationUi.Find(root, "Library.LoopRandom").Current.IsEnabled), "Enable random control");
            await Task.Run(() => ((TogglePattern)ApplicationUi.Find(root, "Library.LoopRandom").GetCurrentPattern(TogglePattern.Pattern)).Toggle());
            await WaitStateAsync(state => state.IsRandom && state.IsPaused, "Enable random playback without resuming");
            await InvokeAsync("Library.LoopPrevious");
            await WaitStateAsync(state => state.IsRandom && state.IsPaused && state.WallpaperUid == paused.WallpaperUid, "Random previous follows playback history");
            await InvokeAsync("Library.LoopNext");
            await WaitStateAsync(state => state.IsRandom && state.IsPaused && state.WallpaperUid == next.WallpaperUid, "Random next replays forward history");
            await Task.Run(() => ApplicationUi.DismissFlyout(ui.MainWindowHandle));

            string disabledUid = group.WallpaperUids.Single(uid => uid != next.WallpaperUid);
            await SetMemberEnabledAsync(disabledUid, false);
            Check((await ReadStateAsync()).WallpaperUid == next.WallpaperUid, "Saving group edits changed the current wallpaper");
            await OpenControlsAsync();
            await InvokeAsync("Library.LoopNext");
            await AppProcessSession.WaitAsync(() => Task.Run(() => ApplicationUi.Find(root, "Library.LoopNext").Current.IsEnabled),
                "Complete selection with one enabled member");
            var unchanged = await ReadStateAsync();
            Check(unchanged.IsPaused && unchanged.IsRandom && unchanged.WallpaperUid == next.WallpaperUid,
                "The next selection ignored the manager's saved disabled member or changed playback options");
            await Task.Run(() => ApplicationUi.DismissFlyout(ui.MainWindowHandle));
            await SetMemberEnabledAsync(disabledUid, true);
            await OpenControlsAsync();
            await InvokeAsync("Library.LoopNext");
            next = await WaitStateAsync(state => state.IsPaused && state.IsRandom && state.WallpaperUid == disabledUid,
                "Re-enabled member becomes selectable without recreating the loop");
            Check(Enumerable.SequenceEqual(storedHash, SHA256.HashData(await File.ReadAllBytesAsync(Constants.CommonPaths.WallpaperLoopsPath))),
                "Restoring the enabled state did not restore the saved group content");
            context.Evidence["LiveGroupEditThroughManagerVerified"] = true;
            await Task.Run(() => ApplicationUi.DismissFlyout(ui.MainWindowHandle));
            await session.CloseUiAsync();
            ui = await session.OpenUiAsync();
            root = await Task.Run(() => {
                var window = AutomationElement.FromHandle(ui.MainWindowHandle);
                ApplicationUi.Select(ApplicationUi.Find(window, "App.Navigation.Library"));
                return window;
            });
            await OpenControlsAsync();
            Check((await ReadStateAsync()).IsPaused, "Reopening UI resumed the paused loop");
            await Task.Run(() => Check(((TogglePattern)ApplicationUi.Find(root, "Library.LoopRandom").GetCurrentPattern(TogglePattern.Pattern))
                .Current.ToggleState == ToggleState.On, "Reopened float did not reflect the running random order"));
            await Task.Run(() => Check(ApplicationUi.SelectedLabel(ApplicationUi.Find(root, "Library.LoopGroup")) == group.Name,
                "Reopened float did not select the running group"));

            var beforeRestart = await ReadStateAsync();
            await Task.Run(() => ApplicationUi.DismissFlyout(ui.MainWindowHandle));
            await session.StopAsync();
            await using var restartedSession = new AppProcessSession();
            await restartedSession.StartAsync(preserveProfile: true);
            ui = await restartedSession.OpenUiAsync();
            root = await Task.Run(() => {
                var window = AutomationElement.FromHandle(ui.MainWindowHandle);
                ApplicationUi.Select(ApplicationUi.Find(window, "App.Navigation.Library"));
                return window;
            });
            await OpenControlsAsync();
            var restored = await WaitStateAsync(state => state.IsActive && state.GroupId == group.Id
                && state.WallpaperUid == beforeRestart.WallpaperUid, "Restore the loop after a complete Core restart");
            Check(restored.IsPaused && restored.IsRandom && restored.IntervalSeconds == beforeRestart.IntervalSeconds,
                "Core restart lost loop pause, order or interval");
            context.Evidence["CoreRestartRestoredLoopState"] = true;
            await InvokeAsync("Library.LoopPlay");
            await WaitStateAsync(state => !state.IsPaused && state.WallpaperUid != next.WallpaperUid, "Resume and switch again");
            // Freeze before comparing the retained player/layout, independently of a due timer.
            await InvokeAsync("Library.LoopPlay");
            var retained = await WaitStateAsync(state => state.IsPaused, "Pause before retaining the current wallpaper");
            using var player = restartedSession.FindChild("VirtualPaper.PlayerWeb.exe") ?? throw new InvalidOperationException("Loop did not start its owned wallpaper player");
            int playerId = player.Id;
            await InvokeAsync("Library.LoopStop");
            await WaitStateAsync(state => !state.IsActive, "Stop loop while retaining the wallpaper");
            Check(!player.HasExited, "Stopping the loop restarted or closed the current player");
            using var retainedPlayer = restartedSession.FindChild("VirtualPaper.PlayerWeb.exe");
            Check(retainedPlayer?.Id == playerId, "Stopping the loop replaced the current player");
            string retainedFolder = retained.WallpaperUid == first.Data.WallpaperUid ? first.Data.FolderPath : second.FolderPath;
            await AppProcessSession.WaitForJsonAsync(Constants.CommonPaths.WallpaperLayoutPath,
                json => json.AsArray().Count == 1 && json[0]?["FolderPath"]?.GetValue<string>() == retainedFolder);
            Check(Enumerable.SequenceEqual(storedHash, SHA256.HashData(await File.ReadAllBytesAsync(Constants.CommonPaths.WallpaperLoopsPath))),
                "Playback commands changed the saved group catalog");
            await InvokeAsync("Library.CloseWallpaper");
            await AppProcessSession.WaitForJsonAsync(Constants.CommonPaths.WallpaperLayoutPath, json => json.AsArray().Count == 0);
            await restartedSession.StopAsync();
            restartedSession.RecordEvidence(context);
            session.RecordEvidence(context);
            context.Evidence["RestartedCoreProcessId"] = restartedSession.CoreId;
            context.Evidence["RestartedUiProcessIds"] = restartedSession.UiIds.ToArray();
            context.Evidence["SequentialTimerPauseNextResumeStopAndUIReopenVerified"] = true;
            context.Evidence["PreviousAndRandomHistoryVerified"] = true;
            context.Evidence["LoopTargetMonitorId"] = targetId;
            context.Evidence["RetainedPlayerProcessId"] = playerId;
            Check(((string[])context.Evidence["RuntimeErrors"]!).Length == 0, "Loop controls logged runtime errors.");
        }
        finally { await store.SaveAsync(original); }

        async Task OpenControlsAsync() {
            await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(root, "Library.DisplayControls")));
            await AppProcessSession.WaitAsync(() => Task.Run(() => ApplicationUi.Find(root, "Library.LoopGroup").Current.IsEnabled), "Load loop float");
        }
        async Task SetMemberEnabledAsync(string uid, bool enabled) {
            await Task.Run(() => {
                ApplicationUi.Invoke(ApplicationUi.Find(root, "Library.More"));
                ApplicationUi.Invoke(ApplicationUi.Find(root, "Library.WallpaperLoop", visible: true));
                var groups = ApplicationUi.Find(root, "WallpaperLoop.Groups");
                var items = groups.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
                Check(items.Count == original.Count + 1, "The group manager did not load the saved catalog");
                ApplicationUi.Select(items[original.Count]);
            });
            await AppProcessSession.WaitAsync(() => Task.Run(() => ((ValuePattern)ApplicationUi.Find(root, "WallpaperLoop.GroupName")
                .GetCurrentPattern(ValuePattern.Pattern)).Current.Value == group.Name), "Select the running group in the manager");
            await Task.Run(() => {
                var list = ApplicationUi.Find(root, "WallpaperLoop.Wallpapers");
                var toggles = list.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>()
                    .Where(item => !item.Current.IsOffscreen && item.TryGetCurrentPattern(TogglePattern.Pattern, out _)).ToArray();
                Check(toggles.Length == group.WallpaperUids.Length, "The manager did not realize both group members");
                var toggle = (TogglePattern)toggles[Array.IndexOf(group.WallpaperUids, uid)].GetCurrentPattern(TogglePattern.Pattern);
                Check((toggle.Current.ToggleState == ToggleState.On) != enabled, "The fixture member was already in the requested state");
                toggle.Toggle();
                ApplicationUi.Invoke(ApplicationUi.Find(root, "PrimaryButton", visible: true));
            });
            await AppProcessSession.WaitAsync(async () => (await store.LoadAsync()).Single(item => item.Id == group.Id)
                .DisabledWallpaperUids.Contains(uid, StringComparer.OrdinalIgnoreCase) != enabled, "Save member state through the manager");
            // Save is complete only after its Core notification finishes; file publication alone is insufficient.
            await AppProcessSession.WaitAsync(() => Task.Run(() => ApplicationUi.Find(root, "WallpaperLoop.GroupName", enabled: false).Current.IsEnabled
                && !ApplicationUi.Find(root, "PrimaryButton", visible: true, enabled: false).Current.IsEnabled), "Complete group save notification");
            await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(root, "CloseButton", visible: true)));
        }
        async Task InvokeAsync(string id) {
            await AppProcessSession.WaitAsync(() => Task.Run(() => ApplicationUi.Find(root, id).Current.IsEnabled), "Enable " + id);
            await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(root, id)));
        }
        async Task<Grpc_WallpaperLoopState> ReadStateAsync() =>
            await control.GetWallpaperLoopStateAsync(new() { MonitorId = targetId }, deadline: DateTime.UtcNow.AddSeconds(5));
        async Task<Grpc_WallpaperLoopState> WaitStateAsync(Func<Grpc_WallpaperLoopState, bool> predicate, string stage) {
            Grpc_WallpaperLoopState? state = null;
            await AppProcessSession.WaitAsync(async () => predicate(state = await ReadStateAsync()), stage);
            return state!;
        }
    }
}
