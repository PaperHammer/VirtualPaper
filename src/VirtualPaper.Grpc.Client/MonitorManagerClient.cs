using System.Collections.ObjectModel;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using GrpcDotNetNamedPipes;
using NLog;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Grpc.Service.MonitorManager;
using VirtualPaper.Models.Cores.Interfaces;
using Monitor = VirtualPaper.Models.Cores.Monitor;
using Rectangle = System.Drawing.Rectangle;

namespace VirtualPaper.Grpc.Client {
    public partial class MonitorManagerClient : IMonitorManagerClient {
        public event EventHandler? MonitorChanged;
        public event EventHandler? MonitorPropertyUpdated;

        public ReadOnlyCollection<IMonitor> Monitors => _monitors.AsReadOnly();
        public IMonitor? PrimaryMonitor { get; private set; }
        public Rectangle VirtulScreenBounds { get; private set; }

        public MonitorManagerClient() : this(new NamedPipeChannel(".", Constants.CoreField.GrpcPipeServerName)) { }

        internal MonitorManagerClient(NamedPipeChannel channel) {
            _client = new Grpc_MonitorManagerService.Grpc_MonitorManagerServiceClient(channel);

            Task.Run(async () => {
                _monitors.AddRange(await GetMonitorsAsync().ConfigureAwait(false));
                VirtulScreenBounds = await GetVirtualScreenBounds().ConfigureAwait(false);
                PrimaryMonitor = _monitors.FirstOrDefault(x => x.IsPrimary);
            }).Wait();

            _ctsMonitorChanged = new CancellationTokenSource();
            _ctsMonitorPropertyChanged = new CancellationTokenSource();
            var monitorChangedToken = _ctsMonitorChanged.Token;
            var monitorPropertyChangedToken = _ctsMonitorPropertyChanged.Token;
            _monitorChangedTask = Task.Run(() => SubscribeMonitorChangedStream(monitorChangedToken));
            _monitorPropertyChangedTask = Task.Run(() => SubscribeMonitorPropertyChangedStream(monitorPropertyChangedToken));
        }

        private async Task<IEnumerable<IMonitor>> GetMonitorsAsync() {
            var resp = await _client.GetMonitorsAsync(new Empty());
            List<IMonitor> monitors = [];
            for (int i = 0; i < resp.Monitors.Count; i++) {
                var monitor = resp.Monitors[i];
                monitors.Add(new Monitor() {
                    DeviceId = monitor.DeviceId,
                    Content = monitor.Content,
                    SystemIndex = monitor.SystemIndex,
                    IsPrimary = monitor.IsPrimary,
                    Bounds = new(
                        monitor.Bounds.X,
                        monitor.Bounds.Y,
                        monitor.Bounds.Width,
                        monitor.Bounds.Height),
                    WorkingArea = new(
                        monitor.WorkingArea.X,
                        monitor.WorkingArea.Y,
                        monitor.WorkingArea.Width,
                        monitor.WorkingArea.Height),
                    ThumbnailPath = monitor.ThumbnailPath,
                });
            }

            return monitors;
        }

        public async Task IdentifyMonitorsAsync() {
            await _client.IdentifyMonitorsAsync(new Empty());
        }

        private async Task<Rectangle> GetVirtualScreenBounds() {
            var resp = await _client.GetVirtualScreenBoundsAsync(new Empty());
            var vsb = new Rectangle(
                        resp.X,
                        resp.Y,
                        resp.Width,
                        resp.Height);
            return vsb;
        }

        private async Task SubscribeMonitorChangedStream(CancellationToken token) {
            try {
                token.ThrowIfCancellationRequested();
                using var call = _client.SubscribeMonitorChanged(new Empty());
                while (await call.ResponseStream.ReadNextAsync(token)) {
                    await _monitorChangedLock.WaitAsync(token);
                    try {
                        var response = call.ResponseStream.Current;

                        _monitors.Clear();
                        _monitors.AddRange(await GetMonitorsAsync().ConfigureAwait(false));
                        VirtulScreenBounds = await GetVirtualScreenBounds().ConfigureAwait(false);
                        PrimaryMonitor = _monitors.FirstOrDefault(x => x.IsPrimary);
                        MonitorChanged?.Invoke(this, EventArgs.Empty);
                    }
                    finally {
                        _monitorChangedLock.Release();
                    }
                }
            }
            catch (Exception ex) when
                        (ex is OperationCanceledException ||
                        (ex is RpcException rpc && rpc.StatusCode == StatusCode.Cancelled)) {
                return;
            }
            catch (Exception e) {
                ArcLog.GetLogger<MonitorManagerClient>().Error(e);
            }
        }

        private async Task SubscribeMonitorPropertyChangedStream(CancellationToken token) {
            try {
                token.ThrowIfCancellationRequested();
                using var call = _client.SubscribeMonitorPropertyChanged(new Empty());
                while (await call.ResponseStream.ReadNextAsync(token)) {
                    await _monitorChangedLock.WaitAsync(token);
                    try {
                        var response = call.ResponseStream.Current;

                        _monitors.Clear();
                        _monitors.AddRange(await GetMonitorsAsync().ConfigureAwait(false));
                        VirtulScreenBounds = await GetVirtualScreenBounds().ConfigureAwait(false);
                        PrimaryMonitor = _monitors.FirstOrDefault(x => x.IsPrimary);
                        MonitorChanged?.Invoke(this, EventArgs.Empty);
                    }
                    finally {
                        _monitorChangedLock.Release();
                    }
                }
            }
            catch (Exception ex) when
                        (ex is OperationCanceledException ||
                        (ex is RpcException rpc && rpc.StatusCode == StatusCode.Cancelled)) {
                return;
            }
            catch (Exception e) {
                ArcLog.GetLogger<MonitorManagerClient>().Error(e);
            }
        }

        #region dispose
        private bool _isDisposed;
        protected virtual void Dispose(bool disposing) {
            if (!_isDisposed) {
                if (disposing) {
                    MonitorChanged = null;
                    MonitorPropertyUpdated = null;
                    try {
                        _ctsMonitorChanged?.Cancel();
                        _ctsMonitorPropertyChanged?.Cancel();
                    }
                    catch (AggregateException ex) { ArcLog.GetLogger<MonitorManagerClient>().Error("Task cancelled during Dispose", ex); }
                    catch (OperationCanceledException) { }

                    // 两个订阅共用信号量，全部退出后再释放
                    _ = Task.WhenAll(_monitorChangedTask, _monitorPropertyChangedTask).ContinueWith(t => {
                        if (t.Exception != null)
                            ArcLog.GetLogger<MonitorManagerClient>().Error(t.Exception);
                        _monitorChangedLock.Dispose();
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

                    _ctsMonitorChanged?.Dispose();
                    _ctsMonitorPropertyChanged?.Dispose();
                }

                _isDisposed = true;
            }
        }

        public void Dispose() {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        #endregion

        private readonly Grpc_MonitorManagerService.Grpc_MonitorManagerServiceClient _client;
        private readonly List<IMonitor> _monitors = [];
        private readonly SemaphoreSlim _monitorChangedLock = new(1, 1);
        private readonly CancellationTokenSource _ctsMonitorChanged;
        private readonly CancellationTokenSource _ctsMonitorPropertyChanged;
        private readonly Task _monitorChangedTask, _monitorPropertyChangedTask;
    }
}
