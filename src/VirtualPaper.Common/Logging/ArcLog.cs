using System.Collections.Concurrent;
using System.Diagnostics;
using NLog;
using Windows.ApplicationModel.Core;

/*
 * 音乐律动后续扩展
 *   后续接系统媒体会话的歌曲信息卡片和播放控制；本地 LRC、在线歌词及曲库另行评估
 *
 * https://github.com/topics/image-to-image 文本生成图像
    1. AI 生成壁纸	接入 Stable Diffusion / ComfyUI
 *
 * https://github.com/topics/webview2
 *
 * https://github.com/topics/win2d
 *
 * 后续待定需求：
 *
 * 光标指针皮肤 - windows 默认图标皮肤
 *
 * macOS 版本
 *
 * diff-update 二期
 *   支持增量更新，如只更新部分文件。
 *   资源管理 - plugins（独立卸载/安装/更新）、ai 功能（独立卸载/安装/更新）
 *
 * 外部 API 支持
 *   支持外部 API 调用，如天气、日历、RSS 等。
 *   支持自定义 API 调用，如天气、日历、RSS 等。
 */

namespace VirtualPaper.Common.Logging {
    /// <summary>
    /// 统一日志入口：支持程序集自动识别、调试输出、缓存
    /// </summary>
    public static class ArcLog {
        /// <summary>
        /// 获取指定类型的日志记录器（自动识别程序集）
        /// </summary>
        public static ArcLoggerProxy GetLogger<T>() => GetLogger(typeof(T));

        public static ArcLoggerProxy GetLogger(Type type) {
            ArgumentNullException.ThrowIfNull(type);

            string loggerName = type.FullName ?? "UnknownTypeFullName";
            return _cache.GetOrAdd(
                loggerName,
                _ => new ArcLoggerProxy(LogManager.GetLogger(loggerName)));
        }

        private static readonly ConcurrentDictionary<string, ArcLoggerProxy> _cache = new();
    }

    /// <summary>
    /// 日志代理：包装 NLog 并在 Debug 模式输出控制台信息
    /// </summary>
    public sealed class ArcLoggerProxy {
        private readonly Logger _inner;

        internal ArcLoggerProxy(Logger inner) {
            _inner = inner;
        }

        [Conditional("DEBUG")]
        private void WriteDebugLine(string level, string? message) {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [{level}] ({_inner.Name}): {message}");
        }

        public void Info(string message) {
            WriteDebugLine("INFO", message);
            _inner.Info(message);
        }

        [Conditional("DEBUG")]
        public void Debug(string message) {
            WriteDebugLine("DEBUG", message);
            _inner.Debug(message);
        }

        public void Warn(string message) {
            WriteDebugLine("WARN", message);
            _inner.Warn(message);
        }

        public void Error(string message, Exception? ex = null) {
            WriteDebugLine("ERROR", $"{message}\n\t{ex}");
            _inner.Error(ex, message);            
        }

        public void Error(Exception ex) {
            WriteDebugLine("ERROR", ex.ToString());
            _inner.Error(ex);
        }
        
        public void Error(UnhandledError ex) {
            WriteDebugLine("ERROR", ex.ToString());
            _inner.Error(ex);
        }

        public void Fatal(string message) {
            WriteDebugLine("FATAL", message);
            _inner.Fatal(message);
        }

        public void Trace(string message) {
            WriteDebugLine("TRACE", message);
            _inner.Trace(message);
        }
    }
}
