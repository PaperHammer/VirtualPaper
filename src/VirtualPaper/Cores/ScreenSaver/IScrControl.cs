namespace VirtualPaper.Cores.ScreenSaver {
    public interface IScrControl : IDisposable {
        bool IsRunning { get; }
        /// <summary>屏保就绪或进程清理后通知，协调器读取当前状态并重新评估桌面策略</summary>
        event EventHandler? RunningChanged;
        void AddToWhiteList(string procName);
        void ChangeLockStatu(bool isLock);
        void RemoveFromWhiteList(string procName);
        Task StartAsync();
        Task<bool> PreviewAsync(CancellationToken token = default);
        void Stop();
    }
}
