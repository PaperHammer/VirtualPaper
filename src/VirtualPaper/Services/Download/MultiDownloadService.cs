using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Downloader;
using VirtualPaper.Common.Utils.Files;
using VirtualPaper.Services.Interfaces;
using IDownloadService = VirtualPaper.Services.Interfaces.IDownloadService;

namespace VirtualPaper.Services.Download {
    public partial class MultiDownloadService : IDownloadService, IDisposable {
        public MultiDownloadService() {
            _parallelDownloaders = new List<DownloadService>();
        }

        private static DownloadService CreateDownloader() {
            //CPU can get toasty.. should rate limit to 100MB/s ?
            var downloadOpt = new DownloadConfiguration() {
                BufferBlockSize = 8000, // usually, hosts support max to 8000 bytes, default values is 8000
                ChunkCount = 4, // 支持多线程断点续传  file parts to download, default value is 1
                //MaximumBytesPerSecond = 1024 * 1024 * 1, // download speed limit
                MaxTryAgainOnFailover = 5, // the maximum number of times to fail
                ParallelDownload = false, // download parts of file as parallel or not. Web value is false
                Timeout = 10000, // timeout (millisecond) Per stream block reader, default values is 1000
                // clear package chunks _data when download completed with failure, default value is false
                ClearPackageOnCompletionWithFailure = false,
                // Before starting the download, reserve the storage space of the file as file size, default value is false
                ReserveStorageSpaceBeforeStartingDownload = false,
            };

            return new DownloadService(downloadOpt);
        }

        /// <summary>
        /// 异步下载文件并逐步返回下载进度。
        /// </summary>
        public async IAsyncEnumerable<DownloadProgress> DownloadAsync(
            Uri uri,
            string saveFilePath,
            [EnumeratorCancellation] CancellationToken token) {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var channel = Channel.CreateUnbounded<DownloadProgress>(
                new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

            void OnProgressChanged(object? sender, DownloadProgressChangedEventArgs e) {
                if (token.IsCancellationRequested)
                    return;

                var percent = (float)e.ProgressPercentage;
                var speed = (float)(e.BytesPerSecondSpeed / 1024.0 / 1024.0); // MB/s
                var remaining = TimeSpan.FromSeconds(
                    e.TotalBytesToReceive > 0
                        ? (e.TotalBytesToReceive - e.ReceivedBytesSize) / Math.Max(e.BytesPerSecondSpeed, 1)
                        : 0);

                // 尝试异步写入通道
                channel.Writer.TryWrite(new DownloadProgress(percent, speed, remaining, e.ReceivedBytesSize, e.TotalBytesToReceive));
            }

            void OnCompleted(object? sender, AsyncCompletedEventArgs e) {
                if (e.Error != null)
                    tcs.TrySetException(e.Error);
                else if (e.Cancelled)
                    tcs.TrySetCanceled(token);
                else
                    tcs.TrySetResult();

                channel.Writer.TryComplete();
            }

            var downloader = _downloader ?? CreateDownloader();
            _downloader = downloader;

            downloader.DownloadProgressChanged += OnProgressChanged;
            downloader.DownloadFileCompleted += OnCompleted;

            var ctr = token.Register(() => {
                var captured = downloader;
                _ = Task.Run(() => { try { captured.Dispose(); } catch { } });
            });

            try {
                var downloadTask = downloader.DownloadFileTaskAsync(uri.AbsoluteUri, saveFilePath, token)
                    .ContinueWith(t => {
                        // 捕获潜在未观察异常
                        if (t.IsFaulted)
                            _ = t.Exception; // 标记已观察
                    }, TaskContinuationOptions.ExecuteSynchronously);

                // 异步读取 Channel 中的进度（消费者）
                await foreach (var progress in channel.Reader.ReadAllAsync(token))
                    yield return progress;

                await Task.WhenAll(downloadTask, tcs.Task);
            }
            finally {
                ctr.Dispose();
                downloader.DownloadProgressChanged -= OnProgressChanged;
                downloader.DownloadFileCompleted -= OnCompleted;

                if (token.IsCancellationRequested) {
                    _downloader = null;
                }
            }
        }

        /// <summary>
        /// 并行下载多个文件，返回聚合后的总进度
        /// </summary>
        public async IAsyncEnumerable<DownloadProgress> DownloadMultipleAsync(
            IEnumerable<(Uri uri, string saveFilePath)> downloads,
            [EnumeratorCancellation] CancellationToken token) {

            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            lock (_parallelDownloaders) {
                // 先登记整批取消信号，尚未创建下载器的任务也能收到取消
                _batchCancellations.Add(cancellation);
            }
            try {
                await foreach (var progress in DownloadBatchAsync(downloads, cancellation))
                    yield return progress;
            }
            finally {
                lock (_parallelDownloaders) {
                    _batchCancellations.Remove(cancellation);
                }
            }
        }

        private async IAsyncEnumerable<DownloadProgress> DownloadBatchAsync(
            IEnumerable<(Uri uri, string saveFilePath)> downloads, CancellationTokenSource cancellation) {
            var token = cancellation.Token;
            var downloadList = downloads.ToList();
            token.ThrowIfCancellationRequested();
            if (downloadList.Count == 0) yield break;

            var channel = Channel.CreateUnbounded<DownloadProgress>(
                new UnboundedChannelOptions { SingleReader = true });

            var perPlugin = new (long received, long total, float speed)[downloadList.Count];
            var lockObj = new object();

            void ReportAggregate() {
                long totalReceived = 0, totalAll = 0;
                float totalSpeed = 0;
                lock (lockObj) {
                    for (int i = 0; i < perPlugin.Length; i++) {
                        totalReceived += perPlugin[i].received;
                        totalAll += perPlugin[i].total;
                        totalSpeed += perPlugin[i].speed;
                    }
                }
                float percent = totalAll > 0 ? (float)totalReceived / totalAll * 100 : 0;
                TimeSpan remaining = totalSpeed > 0
                    ? TimeSpan.FromSeconds((totalAll - totalReceived) / (totalSpeed * 1024.0 * 1024.0))
                    : TimeSpan.Zero;
                channel.Writer.TryWrite(new DownloadProgress(percent, totalSpeed, remaining, totalReceived, totalAll));
            }

            var tasks = downloadList.Select((item, index) => Task.Run(async () => {
                token.ThrowIfCancellationRequested();
                using var downloader = CreateDownloader();
                lock (_parallelDownloaders) {
                    _parallelDownloaders.Add(downloader);
                }
                try {
                    var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                    downloader.DownloadProgressChanged += (s, e) => {
                        if (token.IsCancellationRequested) return;
                        lock (lockObj) {
                            perPlugin[index] = (e.ReceivedBytesSize, e.TotalBytesToReceive, (float)(e.BytesPerSecondSpeed / 1024.0 / 1024.0));
                        }
                        ReportAggregate();
                    };
                    downloader.DownloadFileCompleted += (s, e) => {
                        if (e.Error != null) tcs.TrySetException(e.Error);
                        else if (e.Cancelled) tcs.TrySetCanceled(token);
                        else tcs.TrySetResult();
                    };

                    // 取消同时解除暂停；下载任务结束后再释放下载器，避免 Dispose 与启动并发
                    using var registration = token.Register(downloader.CancelAsync);
                    token.ThrowIfCancellationRequested();
                    try {
                        await downloader.DownloadFileTaskAsync(item.uri.AbsoluteUri, item.saveFilePath, token);
                    }
                    catch (Exception ex) {
                        // 初始化失败可能没有完成事件，也必须结束等待
                        tcs.TrySetException(ex);
                    }
                    await tcs.Task;
                }
                finally {
                    lock (_parallelDownloaders) {
                        _parallelDownloaders.Remove(downloader);
                    }
                }
            }, token)).ToArray();

            async Task CompleteProgressAsync() {
                try {
                    await Task.WhenAll(tasks);
                    channel.Writer.TryComplete();
                }
                catch (Exception ex) { channel.Writer.TryComplete(ex); }
            }
            var completion = CompleteProgressAsync();
            try {
                await foreach (var progress in channel.Reader.ReadAllAsync(token))
                    yield return progress;
            }
            finally {
                // 取消或提前结束枚举时，等待全部任务退出并释放文件句柄后再返回
                await cancellation.CancelAsync();
                await completion;
            }
        }

        /// <summary>
        /// 下载 SHA256.txt 并缓存其内容
        /// </summary>
        public async Task<string> DownloadShaTxtAsync(Uri shaUri, CancellationToken token) {
            ArgumentNullException.ThrowIfNull(shaUri);

            string tempFilePath = Path.Combine(Path.GetTempPath(), $"virtualpaper_sha256_{Guid.NewGuid():N}.txt");

            var downloader = _downloader ?? CreateDownloader();
            _downloader = downloader;

            try {
                await downloader.DownloadFileTaskAsync(shaUri.AbsoluteUri, tempFilePath, token);

                string sha256Content = await File.ReadAllTextAsync(tempFilePath, token);
                sha256Content = sha256Content.Trim();

                if (sha256Content.Length != 64 || !System.Text.RegularExpressions.Regex.IsMatch(sha256Content, @"^[a-fA-F0-9]{64}$"))
                    throw new InvalidDataException("The downloaded SHA256 file format is invalid");

                return sha256Content;
            }
            finally {
                try {
                    if (File.Exists(tempFilePath))
                        File.Delete(tempFilePath);
                }
                catch {
                    // 忽略清理错误
                }
            }
        }

        /// <summary>
        /// 校验下载文件的完整性
        /// </summary>
        /// <param name="filePath">要校验的文件路径</param>
        /// <param name="expectedSha256">预期的SHA256值</param>
        /// <param name="token">取消令牌</param>
        /// <returns>校验结果</returns>
        public async Task<bool> VerifyFileIntegrityAsync(string filePath, string expectedSha256, CancellationToken token = default) {
            return await FileUtil.VerifyFileIntegrityAsync(filePath, expectedSha256, token);
        }


        public void Pause() {
            if (_downloader?.Status == DownloadStatus.Running)
                _downloader.Pause();
            
            List<DownloadService> snapshot;
            lock (_parallelDownloaders) {
                snapshot = _parallelDownloaders.ToList();
            }
            
            Parallel.ForEach(snapshot, downloader => {
                if (downloader.Status == DownloadStatus.Running)
                    downloader.Pause();
            });
        }

        public void Resume() {
            if (_downloader?.Status == DownloadStatus.Paused)
                _downloader.Resume();
            
            List<DownloadService> snapshot;
            lock (_parallelDownloaders) {
                snapshot = _parallelDownloaders.ToList();
            }
            
            Parallel.ForEach(snapshot, downloader => {
                if (downloader.Status == DownloadStatus.Paused)
                    downloader.Resume();
            });
        }

        public Task CancelAsync() {
            Task[] cancellations;
            lock (_parallelDownloaders) {
                // 在锁内发起取消，避免批次退出后取消源已被释放；回调异步执行
                cancellations = _batchCancellations.Select(batch => batch.CancelAsync()).ToArray();
            }
            _downloader?.Dispose();
            _downloader = null;
            return Task.WhenAll(cancellations);
        }

        public void Dispose() {
            CancelAsync().GetAwaiter().GetResult();
        }

        private DownloadService? _downloader;
        private readonly List<DownloadService> _parallelDownloaders;
        private readonly HashSet<CancellationTokenSource> _batchCancellations = [];
    }
}
