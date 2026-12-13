using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using VirtualPaper.Grpc.Client;

namespace VirtualPaper.Core.Test.T_Grpc;

[TestClass]
public class SubscriptionStreamTests {
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ReadNextAsync_ReturnsTheTransportResult(bool available) {
        var stream = new ControlledReader();
        using var cancellation = new CancellationTokenSource();
        var read = stream.ReadNextAsync(cancellation.Token);
        stream.Result.SetResult(available);
        Assert.AreEqual(available, await read);
        Assert.AreEqual(1, stream.ReadCount);
        Assert.IsFalse(stream.ReadToken.CanBeCanceled, "Local cancellation must not enter the transport's queue callback.");
    }

    [TestMethod]
    public async Task ReadNextAsync_CancelledBeforeReading_DoesNotStartATransportRead() {
        var stream = new ControlledReader();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => stream.ReadNextAsync(cancellation.Token));
        Assert.AreEqual(cancellation.Token, error.CancellationToken);
        Assert.AreEqual(0, stream.ReadCount);
    }

    [TestMethod]
    public async Task ReadNextAsync_LocalCancellation_DoesNotWaitForOrCancelTheTransport() {
        var stream = new ControlledReader();
        using var cancellation = new CancellationTokenSource();
        var read = stream.ReadNextAsync(cancellation.Token);
        try {
            cancellation.Cancel();
            var error = await Assert.ThrowsAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(cancellation.Token, error.CancellationToken);
            Assert.IsFalse(stream.Result.Task.IsCompleted, "The RPC call owns transport shutdown; local cancellation only stops waiting.");
            Assert.IsFalse(stream.ReadToken.CanBeCanceled);
        }
        finally {
            // 模拟 using 释放 RPC 调用后，底层读取才收到连接关闭
            stream.Result.TrySetException(new RpcException(new Status(StatusCode.Cancelled, "Closed by the caller.")));
        }
    }

    [TestMethod]
    public async Task ReadNextAsync_TransportFailure_IsPreserved() {
        var stream = new ControlledReader();
        var expected = new RpcException(new Status(StatusCode.Unavailable, "Disconnected."));
        var read = stream.ReadNextAsync(CancellationToken.None);
        stream.Result.SetException(expected);
        Assert.AreSame(expected, await Assert.ThrowsExactlyAsync<RpcException>(() => read));
    }

    [TestMethod]
    public async Task ReadNextAsync_CancelledAsReadCompletes_DoesNotDeliverAnotherNotification() {
        using var cancellation = new CancellationTokenSource();
        var stream = new ControlledReader { OnRead = cancellation.Cancel };
        stream.Result.SetResult(true);
        await Assert.ThrowsAsync<OperationCanceledException>(() => stream.ReadNextAsync(cancellation.Token));
        Assert.AreEqual(1, stream.ReadCount);
    }

    private sealed class ControlledReader : IAsyncStreamReader<Empty> {
        internal TaskCompletionSource<bool> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken ReadToken { get; private set; }
        internal int ReadCount { get; private set; }
        internal Action? OnRead { get; init; }
        public Empty Current { get; } = new();

        public Task<bool> MoveNext(CancellationToken cancellationToken) {
            ReadCount++;
            ReadToken = cancellationToken;
            OnRead?.Invoke();
            return Result.Task;
        }
    }
}
