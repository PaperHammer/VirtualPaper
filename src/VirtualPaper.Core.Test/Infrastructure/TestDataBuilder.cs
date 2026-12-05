using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Cores;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.Infrastructure {
    // WpPlayerData
    // Tests/Infrastructure/TestDataBuilder.cs
    internal static class TestDataBuilder {
        /// <summary>
        /// 创建一个合法的 IWpPlayerData Mock。
        /// 每份数据使用独立目录，避免运行配置与其他测试或历史残留互相影响
        /// 临时文件和目录会追加到 <paramref name="tempFilesToCleanup"/>，由 [TestCleanup] 统一清理
        /// </summary>
        public static Mock<IWpPlayerData> CreateValidPlayerData(
            List<string> tempFilesToCleanup,
            RuntimeType rtype = RuntimeType.RImage,
            string wpId = "wp_test_001") {
            var mock = new Mock<IWpPlayerData>();
            string folder = CreateTempFolder(tempFilesToCleanup, Path.GetTempPath());
            var tempFile = CreateTempFile(tempFilesToCleanup, folder);
            mock.Setup(d => d.WallpaperUid).Returns(wpId);
            mock.Setup(d => d.FilePath).Returns(tempFile);
            mock.Setup(d => d.FolderPath).Returns(folder);
            mock.Setup(d => d.RType).Returns(rtype);
            mock.Setup(d => d.ThumbnailPath).Returns(string.Empty);
            mock.Setup(d => d.WpEffectFilePathUsing).Returns(string.Empty);
            mock.SetupProperty(d => d.Arrangement, WallpaperArrangement.Per);
            return mock;
        }

        /// <summary>
        /// 创建一个带有完整 effect 路径的合法 IWpPlayerData Mock，用于测试 isFromPreview=true 分支。
        /// WpEffectFilePathUsing 为非空（已有应用配置），其余 effect 路径同样指向真实临时文件。
        /// </summary>
        public static Mock<IWpPlayerData> CreateValidPlayerDataWithEffectPaths(
            List<string> tempFilesToCleanup,
            RuntimeType rtype = RuntimeType.RImage,
            string wpId = "wp_preview_001") {
            var mock = CreateValidPlayerData(tempFilesToCleanup, rtype, wpId);
            string previewFolder = CreateTempFolder(tempFilesToCleanup, Constants.CommonPaths.TempDir);
            mock.Setup(d => d.FolderPath).Returns(previewFolder);
            var effectUsing    = CreateTempFile(tempFilesToCleanup, previewFolder);
            var effectTemplate = CreateTempFile(tempFilesToCleanup, previewFolder);
            var effectTemp     = CreateTempFile(tempFilesToCleanup, previewFolder);
            mock.Setup(d => d.WpEffectFilePathUsing).Returns(effectUsing);
            mock.Setup(d => d.WpEffectFilePathTemplate).Returns(effectTemplate);
            mock.Setup(d => d.WpEffectFilePathTemporary).Returns(effectTemp);
            return mock;
        }

        public static Mock<IWpPlayer> CreateWpPlayer(
            IWpPlayerData data,
            IMonitor monitor,
            bool startSuccess = true) {
            var mock = new Mock<IWpPlayer>();
            mock.Setup(p => p.Data).Returns(data);
            mock.Setup(p => p.Monitor).Returns(monitor);
            mock.Setup(p => p.IsExited).Returns(false);
            mock.Setup(p => p.CanUpdate(It.IsAny<IWpPlayerData>()))
                .Returns((IWpPlayerData next) => !mock.Object.IsExited && PlayerWebRuntime.CanReuse(mock.Object.Data.RType, next.RType));
            mock.Setup(p => p.UpdateAsync(It.IsAny<IWpPlayerData>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            mock.Setup(p => p.ProcWindowHandle).Returns(new nint(0xABCD));
            mock.Setup(p => p.ShowAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(startSuccess);
            mock.Setup(p => p.Proc).Returns(Process.GetCurrentProcess());

            EventHandler? closingHandler = null;
            mock.SetupGet(p => p.Closing).Returns(() => closingHandler);
            mock.SetupSet(p => p.Closing = It.IsAny<EventHandler?>())
                .Callback<EventHandler?>(h => closingHandler = h);
            mock.Setup(p => p.Close())
                .Callback(() => {
                    closingHandler?.Invoke(mock.Object, EventArgs.Empty);
                });

            return mock;
        }

        /// <summary>
        /// 清理由 <see cref="CreateValidPlayerData"/> 创建的临时文件和目录
        /// 请在 [TestCleanup] 中调用，传入同一个 list 实例
        /// </summary>
        public static void CleanupTempFiles(List<string> tempFilesToCleanup) {
            foreach (var path in tempFilesToCleanup) {
                try {
                    if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                    else File.Delete(path);
                }
                catch { /* 清理失败不影响测试结果 */ }
            }
            tempFilesToCleanup.Clear();
        }

        private static string CreateTempFolder(List<string> tempFilesToCleanup, string root) {
            string folder = Path.Combine(root, "vp-core-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            tempFilesToCleanup.Add(folder);
            return folder;
        }

        private static string CreateTempFile(List<string> tempFilesToCleanup, string? folder = null) {
            var path = folder == null ? Path.GetTempFileName() : Path.Combine(folder, Path.GetRandomFileName());
            File.WriteAllBytes(path, new byte[100]); // 确保 File.Exists 为 true
            tempFilesToCleanup.Add(path);
            return path;
        }
    }
}
