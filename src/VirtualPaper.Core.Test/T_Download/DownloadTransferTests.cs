using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Services.Download;
using VirtualPaper.Services.Interfaces;

namespace VirtualPaper.Core.Test.T_Download;

[TestClass]
public class DownloadTransferTests {
    private string _root = null!;
    private static readonly byte[] Payload = Enumerable.Range(0, 256 * 1024).Select(i => (byte)(i % 251)).ToArray();

    [TestInitialize]
    public void Initialize() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
        "VirtualPaper.DownloadTests-" + Guid.NewGuid().ToString("N"))).FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    public async Task CompletionGate_HoldsThePayload_WithoutBlockingTheRangeProbe() {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new DownloadTestServer(_ => new(Payload, CompletionGate: completion.Task));
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try {
            using var probe = new HttpRequestMessage(HttpMethod.Get, server.Address);
            probe.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
            using var response = await client.SendAsync(probe);
            CollectionAssert.AreEqual(Payload[..1], await response.Content.ReadAsByteArrayAsync());
            using var payload = await client.GetAsync(server.Address, HttpCompletionOption.ResponseHeadersRead);
            var content = payload.Content.ReadAsByteArrayAsync();
            Assert.IsFalse(content.IsCompleted, "The payload must remain active until the fixture releases it.");
            completion.TrySetResult();
            CollectionAssert.AreEqual(Payload, await content.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { completion.TrySetResult(); }
    }

    [TestMethod]
    public async Task SingleDownload_ReportsProgressAndWritesExactBytes_ThenCanDownloadAgain() {
        await using var server = new DownloadTestServer(_ => new(Payload));
        using var service = new MultiDownloadService();
        for (int i = 0; i < 2; i++) {
            string path = Path.Combine(_root, $"file-{i}.bin");
            var progress = await CollectAsync(service.DownloadAsync(new Uri(server.Address, "payload"), path, default));
            CollectionAssert.AreEqual(Payload, File.ReadAllBytes(path));
            Assert.IsTrue(progress.Any(p => p.Percent >= 100 && p.ReceivedBytes == Payload.Length));
        }
        Assert.IsGreaterThanOrEqualTo(2, server.Requests.Count);
    }

    [TestMethod]
    public async Task MultipleDownloads_WriteEachPayloadAndCompleteAggregateProgress() {
        await using var server = new DownloadTestServer(path => new(path == "/a" ? Payload : Payload[..32768]));
        using var service = new MultiDownloadService();
        string a = Path.Combine(_root, "a.bin"), b = Path.Combine(_root, "b.bin");
        var progress = await CollectAsync(service.DownloadMultipleAsync(
            [(new Uri(server.Address, "a"), a), (new Uri(server.Address, "b"), b)], default));
        CollectionAssert.AreEqual(Payload, File.ReadAllBytes(a));
        CollectionAssert.AreEqual(Payload[..32768], File.ReadAllBytes(b));
        Assert.IsTrue(progress.Any(p => p.Percent >= 100 && p.ReceivedBytes == Payload.Length + 32768));
    }

    [TestMethod]
    public async Task EmptyBatch_DoesNotContactTheServer() {
        using var service = new MultiDownloadService();
        Assert.IsEmpty(await CollectAsync(service.DownloadMultipleAsync([], default)));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task CancelBatchDuringPreparation_DoesNotStartFiles_AndAllowsAnotherBatch(int count) {
        await using var server = new DownloadTestServer(_ => new(Payload));
        using var service = new MultiDownloadService();
        IEnumerable<(Uri uri, string saveFilePath)> PrepareFiles() {
            yield return (server.Address, Path.Combine(_root, "cancelled-0.bin"));
            // 固定在整批操作开始、下载器尚未登记时取消，不依赖线程池调度时机
            service.CancelAsync().GetAwaiter().GetResult();
            for (int i = 1; i < count; i++)
                yield return (server.Address, Path.Combine(_root, $"cancelled-{i}.bin"));
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() => CollectAsync(service.DownloadMultipleAsync(PrepareFiles(), default)));
        Assert.IsEmpty(server.Requests, "Cancellation must cover work that has not registered a downloader yet.");
        Assert.IsEmpty(Directory.GetFiles(_root));

        var retry = Enumerable.Range(0, count).Select(i => (server.Address, Path.Combine(_root, $"retry-{i}.bin"))).ToArray();
        await CollectAsync(service.DownloadMultipleAsync(retry, default));
        foreach (var (_, path) in retry) CollectionAssert.AreEqual(Payload, File.ReadAllBytes(path));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task PreCancelledBatch_DoesNotContactServerOrCreateFiles(int count) {
        await using var server = new DownloadTestServer(_ => new(Payload));
        using var service = new MultiDownloadService();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var files = Enumerable.Range(0, count).Select(i => (server.Address, Path.Combine(_root, $"cancelled-{i}.bin")));

        await Assert.ThrowsAsync<OperationCanceledException>(() => CollectAsync(service.DownloadMultipleAsync(files, cancellation.Token)));
        Assert.IsEmpty(server.Requests);
        Assert.IsEmpty(Directory.GetFiles(_root));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task EndingBatchEnumeration_StopsTransfersAndReleasesFiles(int count) {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new DownloadTestServer(path => new(Payload, CompletionGate: path == "/slow" ? completion.Task : null));
        using var service = new MultiDownloadService();
        var files = Enumerable.Range(0, count).Select(i =>
            (new Uri(server.Address, "slow"), Path.Combine(_root, $"partial-{i}.bin"))).ToArray();
        async Task ReadFirstProgressAsync() {
            await foreach (var progress in service.DownloadMultipleAsync(files, default)) {
                if (progress.ReceivedBytes > 0) return;
            }
            Assert.Fail("The fixture must reach an active transfer before ending enumeration.");
        }

        try {
            await ReadFirstProgressAsync().WaitAsync(TimeSpan.FromSeconds(5));
            foreach (var (_, path) in files) {
                using var file = File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                Assert.IsLessThan(Payload.Length, file.Length, "The gated response cannot have completed normally.");
            }
            string retry = Path.Combine(_root, "retry.bin");
            await CollectAsync(service.DownloadAsync(new Uri(server.Address, "payload"), retry, default));
            CollectionAssert.AreEqual(Payload, File.ReadAllBytes(retry));
        }
        finally { completion.TrySetResult(); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HttpFailure_IsPropagated_AndServiceCanBeReused(bool multiple) {
        await using var server = new DownloadTestServer(path => path == "/missing" ? new([], 404) : new(Payload));
        using var service = new MultiDownloadService();
        string path = Path.Combine(_root, "missing.bin");
        var failed = multiple
            ? service.DownloadMultipleAsync([(new Uri(server.Address, "payload"), Path.Combine(_root, "ok.bin")),
                (new Uri(server.Address, "missing"), path)], default)
            : service.DownloadAsync(new Uri(server.Address, "missing"), path, default);
        var error = await Assert.ThrowsAsync<Exception>(() => CollectAsync(failed));
        Assert.IsNotInstanceOfType<TimeoutException>(error, "Failure must propagate rather than leave the progress channel waiting.");
        Assert.IsNotInstanceOfType<OperationCanceledException>(error, "HTTP failure is not user cancellation.");
        string retry = Path.Combine(_root, "retry.bin");
        await CollectAsync(service.DownloadAsync(new Uri(server.Address, "payload"), retry, default));
        CollectionAssert.AreEqual(Payload, File.ReadAllBytes(retry));
    }

    [TestMethod]
    public async Task BatchInitializationFailure_CompletesWithoutWaitingForTheCompletedEvent() {
        await using var server = new DownloadTestServer(_ => new(Payload));
        using var service = new MultiDownloadService();
        string blocker = Path.Combine(_root, "existing-file");
        File.WriteAllText(blocker, "original");
        string sibling = Path.Combine(_root, "sibling.bin");

        // 下载器在创建父目录时失败，尚未进入会触发完成事件的下载阶段
        await Assert.ThrowsAsync<IOException>(() => CollectAsync(service.DownloadMultipleAsync(
            [(server.Address, Path.Combine(blocker, "invalid.bin")), (server.Address, sibling)], default))
            .WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.AreEqual("original", File.ReadAllText(blocker));
        CollectionAssert.AreEqual(Payload, File.ReadAllBytes(sibling));
        using (File.Open(sibling, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }

        string retry = Path.Combine(_root, "retry.bin");
        await CollectAsync(service.DownloadMultipleAsync([(server.Address, retry)], default));
        CollectionAssert.AreEqual(Payload, File.ReadAllBytes(retry));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CancelPausedBatch_StopsEveryTransferAndReleasesFiles(bool useServiceCancel) {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new DownloadTestServer(_ => new(Payload, DelayPerChunk: 5, CompletionGate: completion.Task));
        using var service = new MultiDownloadService();
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var files = Enumerable.Range(0, 2).Select(i => (server.Address, Path.Combine(_root, $"paused-{i}.bin"))).ToArray();
        var operation = CollectAsync(service.DownloadMultipleAsync(files, cancellation.Token), progress => {
            // 两项均已报告进度后再暂停，确保测试实际覆盖多个运行中的下载器
            if (progress.TotalBytes == 2 * Payload.Length) started.TrySetResult();
        });
        try {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(operation.IsCompleted);
            service.Pause();
            if (useServiceCancel) await service.CancelAsync().WaitAsync(TimeSpan.FromSeconds(5));
            else cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => operation.WaitAsync(TimeSpan.FromSeconds(5)));
            foreach (var (_, path) in files) {
                using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                Assert.IsLessThan(Payload.Length, file.Length);
            }
        }
        finally {
            completion.TrySetResult();
            service.Resume();
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task CancelActiveTransfer_TerminatesAndAllowsAnotherDownload(bool multiple, bool useServiceCancel) {
        // 保留最后一块响应，避免进度通知或线程调度延迟使下载在取消前已经完成
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new DownloadTestServer(path => new(Payload, CompletionGate: path == "/slow" ? completion.Task : null));
        using var service = new MultiDownloadService();
        using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string path = Path.Combine(_root, "cancelled.bin");
        var stream = multiple
            ? service.DownloadMultipleAsync([(new Uri(server.Address, "slow"), path),
                (new Uri(server.Address, "slow"), Path.Combine(_root, "cancelled-2.bin"))], cancel.Token)
            : service.DownloadAsync(new Uri(server.Address, "slow"), path, cancel.Token);
        var operation = CollectAsync(stream, progress => { if (progress.ReceivedBytes > 0) started.TrySetResult(); });
        try {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(operation.IsCompleted, "The server must keep the transfer active until cancellation.");
            // Dispose 在依赖内部同步等待；超时也应释放夹具，不能让整个测试宿主挂起
            if (useServiceCancel) await Task.Run(service.CancelAsync).WaitAsync(TimeSpan.FromSeconds(5));
            else cancel.Cancel();
            var error = await Assert.ThrowsAsync<Exception>(() => operation.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.IsNotInstanceOfType<TimeoutException>(error, "Cancellation must stop the iterator.");
            Assert.IsInstanceOfType<OperationCanceledException>(error);
            string retry = Path.Combine(_root, "retry.bin");
            await CollectAsync(service.DownloadAsync(new Uri(server.Address, "payload"), retry, default));
            CollectionAssert.AreEqual(Payload, File.ReadAllBytes(retry));
        }
        finally { completion.TrySetResult(); }
    }

    [TestMethod]
    public async Task PauseAndResume_StopsProgressUntilResumed_AndPreservesBytes() {
        byte[] large = Enumerable.Range(0, 1024 * 1024).Select(i => (byte)(i % 251)).ToArray();
        await using var server = new DownloadTestServer(_ => new(large, DelayPerChunk: 5));
        using var service = new MultiDownloadService();
        var received = new ConcurrentQueue<long>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string path = Path.Combine(_root, "paused.bin");
        var download = CollectAsync(service.DownloadAsync(server.Address, path, default), p => {
            received.Enqueue(p.ReceivedBytes);
            if (p.ReceivedBytes > 0) started.TrySetResult();
        });
        try {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            service.Pause();
            // Pause is cooperative: an in-flight read and its queued notification
            // may finish later under parallel load. Observe quiescence first.
            long pausedAt = received.Last();
            int quietSamples = 0;
            using var settling = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (quietSamples < 2) {
                await Task.Delay(200, settling.Token);
                long current = received.Last();
                quietSamples = current == pausedAt ? quietSamples + 1 : 0;
                pausedAt = current;
                Assert.IsFalse(download.IsCompleted, "The transfer completed instead of staying paused.");
            }
            await Task.Delay(200);
            Assert.AreEqual(pausedAt, received.Last());
            Assert.IsFalse(download.IsCompleted);
        }
        finally { service.Resume(); }
        await download;
        CollectionAssert.AreEqual(large, File.ReadAllBytes(path));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DisposingServiceProvider_CancelsItsActiveDownload(bool multiple) {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new DownloadTestServer(_ => new(Payload, CompletionGate: completion.Task));
        using var provider = new ServiceCollection().AddSingleton<MultiDownloadService>().BuildServiceProvider();
        var service = provider.GetRequiredService<MultiDownloadService>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stream = multiple
            ? service.DownloadMultipleAsync([(server.Address, Path.Combine(_root, "disposed.bin")),
                (server.Address, Path.Combine(_root, "disposed-2.bin"))], default)
            : service.DownloadAsync(server.Address, Path.Combine(_root, "disposed.bin"), default);
        var operation = CollectAsync(stream,
            p => { if (p.ReceivedBytes > 0) started.TrySetResult(); });
        try {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Run(provider.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<OperationCanceledException>(() => operation.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { completion.TrySetResult(); }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ShaResponse_IsValidatedRatherThanAcceptingArbitraryText(bool valid) {
        string text = valid ? "\r\n" + new string('a', 64) + "\n" : "not-a-checksum";
        await using var server = new DownloadTestServer(_ => new(Encoding.UTF8.GetBytes(text)));
        using var service = new MultiDownloadService();
        if (valid) Assert.AreEqual(new string('a', 64), await service.DownloadShaTxtAsync(server.Address, default));
        else await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadShaTxtAsync(server.Address, default));
    }

    private static async Task<List<DownloadProgress>> CollectAsync(IAsyncEnumerable<DownloadProgress> source,
        Action<DownloadProgress>? observe = null) {
        async Task<List<DownloadProgress>> ReadAsync() {
            var values = new List<DownloadProgress>();
            await foreach (var value in source) { values.Add(value); observe?.Invoke(value); }
            return values;
        }
        return await ReadAsync().WaitAsync(TimeSpan.FromSeconds(15));
    }
}
