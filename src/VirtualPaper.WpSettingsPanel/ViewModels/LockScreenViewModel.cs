using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using VirtualPaper.Common.Logging;
using VirtualPaper.Models.Mvvm;
using VirtualPaper.WpSettingsPanel.Utils;
using VirtualPaper.WpSettingsPanel.Utils.Interfaces;

namespace VirtualPaper.WpSettingsPanel.ViewModels;

public sealed class LockScreenViewModel(ILockScreenService system) : ObservableObject {
    public bool IsBusy => _isBusy;
    public string MessageKey => _messageKey;
    public bool IsError => _isError;
    public bool HasChanges => _selectedFingerprint != null
        && (_appliedFingerprint == null || !_selectedFingerprint.AsSpan().SequenceEqual(_appliedFingerprint));
    public bool CanApply => HasChanges && !IsBusy;

    public Task<byte[]?> ReadCurrentAsync(CancellationToken token = default) => ReadPreviewAsync(null, token);
    internal Task<byte[]?> ReadSelectionAsync(string path, CancellationToken token = default) => ReadPreviewAsync(path, token);

    private async Task<byte[]?> ReadPreviewAsync(string? path, CancellationToken token) {
        if (_isBusy) return null;
        SetBusy(true);
        if (path == null) {
            // 刷新回到系统当前图片，放弃尚未应用的选择
            _appliedFingerprint = null;
            DiscardSelection();
        }
        else SetMessage(string.Empty);
        try {
            using var source = path == null ? await system.OpenCurrentImageAsync(token) : await OpenSelectionAsync(path, token);
            byte[] bytes = await ReadPreviewBytesAsync(source, token);
            if (path == null) _appliedFingerprint = SHA256.HashData(bytes);
            return bytes;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) {
            if (path == null) ReportPreviewError(ex);
            else ReportApplyError(ex);
            return null;
        }
        finally { SetBusy(false); }
    }

    // 页面成功解码后才接纳选择；只保存路径和摘要，不长期保留原图字节
    internal void SelectImage(string path, byte[] bytes) {
        string fullPath = Path.GetFullPath(path);
        byte[] fingerprint = SHA256.HashData(bytes);
        _selectedPath = fullPath;
        _selectedFingerprint = fingerprint;
        NotifySelectionChanged();
    }

    internal void DiscardSelection() {
        _selectedPath = null;
        _selectedFingerprint = null;
        NotifySelectionChanged();
    }

    public async Task<bool> ApplyAsync(CancellationToken token = default) {
        if (!CanApply || _selectedPath == null) return false;
        string path = _selectedPath;
        byte[] fingerprint = _selectedFingerprint!;
        SetBusy(true);
        SetMessage(string.Empty);
        try {
            // 预览后文件可能被修改；确认内容未变，且读取期间禁止写入，避免应用另一份内容
            using var source = await OpenSelectionAsync(path, token);
            if (source.Length > MaxPreviewBytes) throw new InvalidDataException("The selected image is too large.");
            byte[] current = await SHA256.HashDataAsync(source, token);
            if (!fingerprint.AsSpan().SequenceEqual(current))
                throw new InvalidDataException("The selected image changed. Select it again before applying.");
            token.ThrowIfCancellationRequested();
            await system.SetImageAsync(path, token);
            _appliedFingerprint = fingerprint;
            NotifySelectionChanged();
            SetMessage("InfobarMsg_Success");
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { ReportApplyError(ex); return false; }
        finally { SetBusy(false); }
    }

    private static Task<FileStream> OpenSelectionAsync(string path, CancellationToken token) => Task.Run(() => {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path) || !LockScreenImageFormats.IsSupported(path))
            throw new InvalidDataException("The selected lock screen image format is unsupported.");
        return new FileStream(Path.GetFullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }, token);

    private static async Task<byte[]> ReadPreviewBytesAsync(Stream source, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (source.CanSeek && source.Length > MaxPreviewBytes) throw new InvalidDataException("Lock screen preview is too large.");
        using var image = new MemoryStream();
        byte[] buffer = new byte[64 * 1024];
        int count;
        while ((count = await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0) {
            if (image.Length + count > MaxPreviewBytes) throw new InvalidDataException("Lock screen preview is too large.");
            await image.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        if (image.Length == 0) throw new InvalidDataException("Lock screen preview is empty.");
        return image.ToArray();
    }

    public async Task<bool> OpenWindowsSettingsAsync() {
        if (_isBusy) return false;
        SetBusy(true);
        SetMessage(string.Empty);
        try {
            bool opened = await system.OpenWindowsSettingsAsync();
            if (!opened) SetMessage("LockScreen_SettingsFailed", error: true);
            return opened;
        }
        catch (Exception ex) {
            ArcLog.GetLogger<LockScreenViewModel>().Error(ex);
            SetMessage("LockScreen_SettingsFailed", error: true);
            return false;
        }
        finally { SetBusy(false); }
    }

    internal void ReportPreviewError(Exception exception) {
        // 预览状态由图片区域呈现，不能覆盖设置图片或打开系统设置的操作结果
        ArcLog.GetLogger<LockScreenViewModel>().Warn($"Lock screen preview is unavailable: {exception.Message}");
    }

    internal void ReportApplyError(Exception exception) {
        ArcLog.GetLogger<LockScreenViewModel>().Error(exception);
        SetMessage("LockScreen_ApplyFailed", error: true);
    }

    internal static (int Width, int Height) GetPreviewDecodeSize(uint width, uint height) {
        if (width == 0 || height == 0) throw new InvalidDataException("Lock screen image dimensions are empty.");
        double scale = Math.Min(1, Math.Min(1200d / width, 680d / height));
        return (Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)));
    }

    private void SetBusy(bool busy) {
        _isBusy = busy; OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(CanApply));
    }
    private void NotifySelectionChanged() { OnPropertyChanged(nameof(HasChanges)); OnPropertyChanged(nameof(CanApply)); }
    private void SetMessage(string key, bool error = false) {
        _messageKey = key; _isError = error;
        OnPropertyChanged(nameof(MessageKey)); OnPropertyChanged(nameof(IsError));
    }

    internal const int MaxPreviewBytes = 32 * 1024 * 1024;
    private bool _isBusy;
    private string _messageKey = string.Empty;
    private bool _isError;
    private string? _selectedPath;
    private byte[]? _selectedFingerprint;
    private byte[]? _appliedFingerprint;
}
