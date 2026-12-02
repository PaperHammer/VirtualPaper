using System.Collections.Concurrent;
using System.Diagnostics;
using NLog;
using Windows.ApplicationModel.Core;

/*
 *
 * https://github.com/topics/style-transfer 优化
 *
 * https://github.com/topics/super-resolution 优化
    1. 视频超分
    2. 硬件加速下-提高分辨率，如 8x
 *
 * https://github.com/topics/image-to-image 文本生成图像
    1. AI 生成壁纸	接入 Stable Diffusion / ComfyUI
 *
 * https://github.com/topics/webview2
 *
 * https://github.com/topics/win2d
 *
 * https://github.com/topics/screensaver 优化
 *
 * readme 更新相关内容及添加时间感知介绍
 *
 * 后续需求：
 *
 * 音乐桌面壁纸：先做音乐律动、歌曲信息卡片及播放控制。
 *   宿主统一采集和分析输出音频，读取支持的系统媒体会话，再分发给各屏壁纸。
 *   后续评估本地 LRC 歌词；在线歌词、乐评、曲库及自带播放器另行确定范围。
 *
 * diff-update 二期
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
