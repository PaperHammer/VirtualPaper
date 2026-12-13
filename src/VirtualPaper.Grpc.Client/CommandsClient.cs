using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using GrpcDotNetNamedPipes;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.Files;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Grpc.Service.Commands;

namespace VirtualPaper.Grpc.Client {
    public class CommandsClient : ICommandsClient {
        public event EventHandler<int>? UIRecieveCmd;

        public CommandsClient() : this(new NamedPipeChannel(".", Constants.CoreField.GrpcPipeServerName)) { }

        internal CommandsClient(NamedPipeChannel channel) {
            _client = new Grpc_CommandsService.Grpc_CommandsServiceClient(channel);

            _ctsUIRecievedCmd = new CancellationTokenSource();
            var uiRecievedCmdToken = _ctsUIRecievedCmd.Token;
            _uiRecievedCmdTask = Task.Run(() => SubscribeUIRecievedCmdTaskStream(uiRecievedCmdToken));
        }

        public async Task ShowUIAsync() {
            await _client.ShowUIAsync(new Empty());
        }

        public async Task<ProjectOpenRequest?> GetPendingProjectOpenAsync() {
            try {
                var response = await _client.GetPendingProjectOpenAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5));
                return response.Id.Length == 0 ? null : new(response.Id, response.Paths.ToArray());
            }
            // An independently updated UI plugin may still connect to an older Core.
            catch (RpcException ex) when (ex.StatusCode == StatusCode.Unimplemented) { return null; }
        }

        public async Task CompleteProjectOpenAsync(string requestId) {
            await _client.CompleteProjectOpenAsync(new Grpc_ProjectOpenId { Id = requestId }, deadline: DateTime.UtcNow.AddSeconds(5));
        }

        public async Task CloseUIAsync() {
            await _client.CloseUIAsync(new Empty());
        }

        public async Task NotifyUIClosingAsync() {
            await _client.NotifyUIClosingAsync(new Grpc_UIClosing { ProcessId = Environment.ProcessId },
                deadline: DateTime.UtcNow.AddSeconds(2));
        }

        public async Task RequestInstallAsync() {
            await _client.RequestInstallAsync(new Empty());
        }

        public async Task RestartUIAsync() {
            await _client.RestartUIAsync(new Empty());
        }

        public async Task ShowDebugViewAsync() {
            await _client.ShowDebugViewAsync(new Empty());
        }

        public async Task ShutDownAsync() {
            await _client.ShutDownAsync(new Empty());
        }

        private async Task SubscribeUIRecievedCmdTaskStream(CancellationToken token) {
            try {
                token.ThrowIfCancellationRequested();
                using var call = _client.SubscribeUIRecievedCmd(new Empty());
                while (await call.ResponseStream.ReadNextAsync(token)) {
                    await _recieveCmdLock.WaitAsync(token);
                    try {
                        var response = call.ResponseStream.Current;

                        UIRecieveCmd?.Invoke(this, response.IpcMsg);
                    }
                    finally {
                        _recieveCmdLock.Release();
                    }
                }
            }
            catch (Exception ex) when
                        (ex is OperationCanceledException ||
                        (ex is RpcException rpc && rpc.StatusCode == StatusCode.Cancelled)) {
                return;
            }
            catch (Exception e) {
                ArcLog.GetLogger<CommandsClient>().Error(e);
            }
        }

        #region dispose
        private bool _isDisposed;
        protected virtual void Dispose(bool disposing) {
            if (!_isDisposed) {
                if (disposing) {
                    UIRecieveCmd = null;
                    try {
                        _ctsUIRecievedCmd?.Cancel();
                    }
                    catch (AggregateException ex) { ArcLog.GetLogger<CommandsClient>().Error("Task cancelled during Dispose", ex); }
                    catch (OperationCanceledException) { }

                    // 订阅任务的 finally 仍可能归还信号量，等待退出后再释放
                    _ = _uiRecievedCmdTask.ContinueWith(t => {
                        if (t.Exception != null)
                            ArcLog.GetLogger<CommandsClient>().Error(t.Exception);
                        _recieveCmdLock.Dispose();
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

                    _ctsUIRecievedCmd?.Dispose();
                }

                _isDisposed = true;
            }
        }

        public void Dispose() {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        #endregion

        private readonly Grpc_CommandsService.Grpc_CommandsServiceClient _client;
        private readonly SemaphoreSlim _recieveCmdLock = new(1, 1);
        private readonly CancellationTokenSource _ctsUIRecievedCmd;
        private readonly Task _uiRecievedCmdTask;
    }
}
