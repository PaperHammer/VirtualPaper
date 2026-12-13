namespace VirtualPaper.Grpc.Client.Interfaces {
    public interface IScrCommandsClient : IDisposable {
        void AddToWhiteList(string procName);
        void ChangeLockStatu(bool isLock);
        void RemoveFromWhiteList(string procName);
        void Start();
        void Stop();
        Task<bool> PreviewAsync(CancellationToken token = default);
    }
}
