using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System.UserProfile;

namespace VirtualPaper.WpSettingsPanel.Utils;

internal static class LockScreenImageReader {
    internal static Task<Stream> OpenCurrentAsync(CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        // GetImageStream 在来源不可用时可能仍返回系统默认图，不能用它确认当前背景
        // 只读取 Windows 明确提供的原始图片；聚焦等模式未提供文件来源时显示预览不可用
        return OpenFileAsync(LockScreen.OriginalImageFile, token);
    }

    internal static async Task<Stream> OpenFileAsync(Uri? source, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        if (source is not { IsAbsoluteUri: true } || (!source.IsFile && source.Scheme is not ("ms-appdata" or "ms-appx")))
            throw new InvalidDataException("Windows did not provide an identifiable lock screen image file.");

        var file = source.IsFile
            ? await StorageFile.GetFileFromPathAsync(source.LocalPath).AsTask(token)
            : await StorageFile.GetFileFromApplicationUriAsync(source).AsTask(token);
        token.ThrowIfCancellationRequested();
        // 等待打开完成后接管流；取消发生在打开过程中时也能释放迟到的资源
        var stream = await file.OpenStreamForReadAsync();
        if (token.IsCancellationRequested) {
            stream.Dispose();
            token.ThrowIfCancellationRequested();
        }
        return stream;
    }
}
