using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.Grpc.Service.CommonModels;

namespace VirtualPaper.DataAssistor;

public static partial class DataAssist {
    public static Grpc_ScreenSaverOverlay ScreenSaverOverlayToGrpc(ScreenSaverOverlayOptions? options) {
        options = (options ?? new()).Normalize();
        return new() {
            ShowClock = options.ShowClock, ShowDate = options.ShowDate, ShowTitle = options.ShowTitle,
            Position = (int)options.Position, Size = (int)options.Size, Opacity = options.Opacity, Drift = options.Drift,
            TitlePosition = (int)options.TitlePosition, TimeStyle = (int)options.TimeStyle, DateStyle = (int)options.DateStyle,
        };
    }

    public static ScreenSaverOverlayOptions GrpcToScreenSaverOverlay(Grpc_ScreenSaverOverlay message, ScreenSaverOverlayOptions? previous = null) {
        previous ??= new();
        // 旧客户端只认识时间和日期；新增字段未传时沿用已有值，显式 false 仍表示关闭
        return new ScreenSaverOverlayOptions {
            ShowClock = message.ShowClock, ShowDate = message.ShowDate,
            ShowTitle = message.HasShowTitle ? message.ShowTitle : previous.ShowTitle,
            Position = message.HasPosition ? (ScreenSaverOverlayPosition)message.Position : previous.Position,
            TitlePosition = message.HasTitlePosition ? (ScreenSaverOverlayPosition)message.TitlePosition : previous.TitlePosition,
            TimeStyle = message.HasTimeStyle ? (ScreenSaverTimeStyle)message.TimeStyle : previous.TimeStyle,
            DateStyle = message.HasDateStyle ? (ScreenSaverDateStyle)message.DateStyle : previous.DateStyle,
            Size = message.HasSize ? (ScreenSaverOverlaySize)message.Size : previous.Size,
            Opacity = message.HasOpacity ? message.Opacity : previous.Opacity,
            Drift = message.HasDrift ? message.Drift : previous.Drift,
        }.Normalize();
    }
}
