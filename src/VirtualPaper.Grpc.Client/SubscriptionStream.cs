using Grpc.Core;

namespace VirtualPaper.Grpc.Client;

internal static class SubscriptionStream {
    internal static async Task<bool> ReadNextAsync<T>(this IAsyncStreamReader<T> stream, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        // 只取消本地等待，避免 NamedPipes 的队列取消回调与接收线程互等
        // 调用方退出 using 后由 RPC Dispose 发送取消消息，结束服务端订阅
        var read = stream.MoveNext(CancellationToken.None);
        try {
            bool available = await read.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return available;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) {
            // 本地等待先结束时，仍观察底层读取稍后返回的异常，不保留客户端引用
            _ = read.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }
}
