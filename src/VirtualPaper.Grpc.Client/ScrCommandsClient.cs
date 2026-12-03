using Google.Protobuf.WellKnownTypes;
using GrpcDotNetNamedPipes;
using VirtualPaper.Common;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Grpc.Service.ScrCommands;

namespace VirtualPaper.Grpc.Client {
    public class ScrCommandsClient : IScrCommandsClient {
        public ScrCommandsClient() : this(new NamedPipeChannel(".", Constants.CoreField.GrpcPipeServerName)) { }

        internal ScrCommandsClient(NamedPipeChannel channel) {
            _client = new Grpc_ScrCommandsService.Grpc_ScrCommandsServiceClient(channel);
        }

        public async Task<bool> PreviewAsync(CancellationToken token = default) =>
            (await _client.PreviewAsync(new Empty(), cancellationToken: token)).Value;

        public async void Start() {
            await _client.StartAsync(new Empty());
        }

        public async void Stop() {
            await _client.StopAsync(new Empty());
        }

        public async void ChangeLockStatu(bool isLock) {
            await _client.ChangeLockStatuAsync(new Grpc_LockData() {
                IsLock = isLock,
            });
        }

        public void AddToWhiteList(string procName) {
            _client.AddToWhiteListAsync(new Grpc_ProcInfoData() {
                ProcName = procName,
            });
        }

        public void RemoveFromWhiteList(string procName) {
            _client.RemoveFromWhiteListAsync(new Grpc_ProcInfoData() {
                ProcName = procName,
            });
        }

        #region Dispose
        private bool _isDisposed;
        protected virtual void Dispose(bool disposing) {
            if (_isDisposed) return;

            if (disposing) {
            }

            _isDisposed = true;
        }

        public void Dispose() {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        #endregion

        private readonly Grpc_ScrCommandsService.Grpc_ScrCommandsServiceClient _client;
    }
}
