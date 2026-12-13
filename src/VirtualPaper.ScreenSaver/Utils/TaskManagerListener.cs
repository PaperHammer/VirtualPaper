using VirtualPaper.Common.Utils.PInvoke;

namespace VirtualPaper.ScreenSaver.Utils {
    internal class TaskManagerListener() {
        public async Task RunAsync(CancellationToken token) {
            try {
                while (!token.IsCancellationRequested) {
                    if (IsTaskManagerActive()) {
                        App.ShutDown();
                        return;
                    }

                    await Task.Delay(1000, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        private bool IsTaskManagerActive() {
            IntPtr hWnd = Native.FindWindow("TaskManagerWindow", null!);
            if (hWnd == IntPtr.Zero) {
                return false;
            }

            if (!Native.IsWindowVisible(hWnd)) {
                return false;
            }

            _ = Native.GetWindowThreadProcessId(hWnd, out int processId);
            if (processId == Environment.ProcessId) {
                return false;
            }

            return true;
        }
    }
}
