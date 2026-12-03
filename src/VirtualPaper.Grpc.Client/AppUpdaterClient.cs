using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using GrpcDotNetNamedPipes;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Cores.AppUpdate.Models;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Grpc.Service.Update;
using VirtualPaper.Models.AppUpdate;
using VirtualPaper.Models.Events;

namespace VirtualPaper.Grpc.Client {
    public partial class AppUpdaterClient : IAppUpdaterClient {
        public event EventHandler<AppUpdaterEventArgs>? UpdateChecked;

        public AppUpdateStatus Status { get; private set; } = AppUpdateStatus.Notchecked;
        //public DateTime LastCheckTime { get; private set; } = DateTime.MinValue;
        //public Version LastCheckVersion { get; private set; } = new Version(0, 0, 0, 0);
        //public string LastCheckChangelog { get; private set; } = string.Empty;
        //public Uri LastCheckUri { get; private set; }
        //public Uri LastCheckShaUri { get; private set; }
        public ReleaseInfo Release { get; private set; } = new ReleaseInfo();

        public AppUpdaterClient() : this(new NamedPipeChannel(".", Constants.CoreField.GrpcPipeServerName)) { }

        internal AppUpdaterClient(NamedPipeChannel channel) {
            _client = new Grpc_UpdateService.Grpc_UpdateServiceClient(channel);

            Task.Run(() => {
                UpdateStatusRefresh().ConfigureAwait(false);
            }).Wait();

            _cancellationTokenUpdateChecked = new CancellationTokenSource();
            var updateCheckedToken = _cancellationTokenUpdateChecked.Token;
            _updateCheckedChangedTask = Task.Run(() => SubscribeUpdateCheckedStream(updateCheckedToken));
        }

        public async Task CheckUpdateAsync() {
            await _client.CheckUpdateAsync(new Empty());
        }

        public async Task StartDownloadAsync() {
            await _client.StartDownloadAsync(new Empty());
        }

        private async Task UpdateStatusRefresh() {
            var resp = await _client.GetUpdateStatusAsync(new Empty());
            Status = (AppUpdateStatus)((int)resp.Status);
            Release.CheckedTime = resp.CheckedTime.ToDateTime().ToLocalTime();
            Release.Changelog = resp.Changelog;
            Release.AppBuild = resp.AppBuild;
            try {
                Release.Version = string.IsNullOrEmpty(resp.Version) ? null : new Version(resp.Version);
                Release.InstallerUri = string.IsNullOrEmpty(resp.InstallerUri) ? null : new Uri(resp.InstallerUri);
                Release.InstallerShaUri = string.IsNullOrEmpty(resp.InstallerShaUri) ? null : new Uri(resp.InstallerShaUri);
                Release.PluginPatchUri = string.IsNullOrEmpty(resp.PluginPatchUri) ? null : new Uri(resp.PluginPatchUri);
                Release.PluginPatchSha256Uri = string.IsNullOrEmpty(resp.PluginPatchSha256Uri) ? null : new Uri(resp.PluginPatchSha256Uri);
                if (!string.IsNullOrEmpty(resp.AppCompManifest)) {
                    Release.AppCompManifest = System.Text.Json.JsonSerializer.Deserialize(resp.AppCompManifest, UpdateManifestContext.Default.AppCompManifest);
                }
            }
            catch { /* TODO */ }
        }

        private async Task SubscribeUpdateCheckedStream(CancellationToken token) {
            try {
                token.ThrowIfCancellationRequested();
                using var call = _client.SubscribeUpdateChecked(new Empty());
                while (await call.ResponseStream.ReadNextAsync(token)) {
                    await _updateCheckedLock.WaitAsync(token);
                    try {
                        var resp = call.ResponseStream.Current;
                        await UpdateStatusRefresh();
                        UpdateChecked?.Invoke(this, new AppUpdaterEventArgs(Status, Release));
                    }
                    finally {
                        _updateCheckedLock.Release();
                    }
                }
            }
            catch (Exception ex) when
                        (ex is OperationCanceledException ||
                        (ex is RpcException rpc && rpc.StatusCode == StatusCode.Cancelled)) {
                return;
            }
            catch (Exception e) {
                ArcLog.GetLogger<AppUpdaterClient>().Error(e);
            }
        }

        #region Dispose
        private bool _isDisposed;
        protected virtual void Dispose(bool disposing) {
            if (!_isDisposed) {
                if (disposing) {
                    UpdateChecked = null;
                    try {
                        _cancellationTokenUpdateChecked?.Cancel();
                    }
                    catch (AggregateException ex) { ArcLog.GetLogger<AppUpdaterClient>().Error("Task cancelled during Dispose", ex); }
                    catch (OperationCanceledException) { }

                    // 订阅任务的 finally 仍可能归还信号量，等待退出后再释放
                    _ = _updateCheckedChangedTask.ContinueWith(t => {
                        if (t.Exception != null)
                            ArcLog.GetLogger<AppUpdaterClient>().Error(t.Exception);
                        _updateCheckedLock.Dispose();
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

                    _cancellationTokenUpdateChecked?.Dispose();
                }
                _isDisposed = true;
            }
        }

        public void Dispose() {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        #endregion

        private readonly Grpc_UpdateService.Grpc_UpdateServiceClient _client;
        private readonly SemaphoreSlim _updateCheckedLock = new(1, 1);
        private readonly CancellationTokenSource _cancellationTokenUpdateChecked;
        private readonly Task _updateCheckedChangedTask;
    }
}
