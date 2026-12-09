using System.Threading.Channels;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using VirtualPaper.Cores.SystemAudio;
using VirtualPaper.DataAssistor;
using VirtualPaper.Grpc.Service.SystemAudio;

namespace VirtualPaper.GrpcServers;

/// <summary>通过 Core 的 gRPC 接口提供音频状态、启停和订阅，采集会话及同意设置由采集服务处理</summary>
public sealed class SystemAudioServer(ISystemAudioCaptureService audio) : Grpc_SystemAudioService.Grpc_SystemAudioServiceBase {
    /// <summary>只读取当前快照，本请求不会启用采集</summary>
    public override Task<Grpc_SystemAudioState> GetState(Empty request, ServerCallContext context) =>
        Task.FromResult(DataAssist.SystemAudioToGrpc(audio.Current));

    /// <summary>将客户端的启停请求交给采集服务，返回操作后的当前状态</summary>
    public override async Task<Grpc_SystemAudioState> SetEnabled(Grpc_SystemAudioEnabled request, ServerCallContext context) =>
        DataAssist.SystemAudioToGrpc(await audio.SetEnabledAsync(request.Enabled, context.CancellationToken));

    /// <summary>订阅后先发送当前快照，后续合并变化通知；流中只包含状态与音量，不包含原始音频</summary>
    public override async Task SubscribeState(Empty request, IServerStreamWriter<Grpc_SystemAudioState> stream, ServerCallContext context) {
        // 只排队通知，写出时读取最新状态；容量为 1，慢客户端不会积压中间音量快照
        var signals = System.Threading.Channels.Channel.CreateBounded<byte>(new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
        void Changed(object? sender, EventArgs args) => signals.Writer.TryWrite(0);
        audio.StateChanged += Changed;
        try {
            signals.Writer.TryWrite(0);
            await foreach (var _ in signals.Reader.ReadAllAsync(context.CancellationToken))
                await stream.WriteAsync(DataAssist.SystemAudioToGrpc(audio.Current)).WaitAsync(context.CancellationToken);
        }
        // 连接结束后解除订阅，避免采集服务长期持有已断开客户端的通知回调
        finally { audio.StateChanged -= Changed; signals.Writer.TryComplete(); }
    }
}
