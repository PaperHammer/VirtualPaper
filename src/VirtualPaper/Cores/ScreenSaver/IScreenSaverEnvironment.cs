namespace VirtualPaper.Cores.ScreenSaver;

public interface IScreenSaverEnvironment : IDisposable {
    bool IsAvailable { get; }
    event EventHandler? AvailabilityChanged;

    void RegisterNotifications(nint window);
    void OnWndProc(int message, nint wParam, nint lParam);
}
