using System;
using System.IO;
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

    public async Task<byte[]?> ReadCurrentAsync(CancellationToken token = default) {
        if (_isBusy) return null;
        SetBusy(true);
        try {
            using var source = await system.OpenCurrentImageAsync(token);
            token.ThrowIfCancellationRequested();
            if (source.CanSeek && source.Length > MaxPreviewBytes) throw new InvalidDataException("Lock screen preview is too large.");
            using var image = new MemoryStream();
            byte[] buffer = new byte[64 * 1024];
            int count;
            while ((count = await source.ReadAsync(buffer.AsMemory(), token)) > 0) {
                // 预览读取有界，不限制实际应用图片的大小，也不持久化系统图片
                if (image.Length + count > MaxPreviewBytes) throw new InvalidDataException("Lock screen preview is too large.");
                await image.WriteAsync(buffer.AsMemory(0, count), token);
            }
            token.ThrowIfCancellationRequested();
            if (image.Length == 0) throw new InvalidDataException("Lock screen preview is empty.");
            return image.ToArray();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { ReportPreviewError(ex); return null; }
        finally { SetBusy(false); }
    }

    public async Task<bool> ApplyAsync(string path, CancellationToken token = default) {
        if (_isBusy) return false;
        SetBusy(true);
        SetMessage(string.Empty);
        try {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path) || !LockScreenImageFormats.IsSupported(path) || !await Task.Run(() => File.Exists(path), token))
                throw new FileNotFoundException("Lock screen image is unavailable.", path);
            await system.SetImageAsync(path, token);
            SetMessage("InfobarMsg_Success");
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { ReportApplyError(ex); return false; }
        finally { SetBusy(false); }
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

    private void SetBusy(bool busy) { _isBusy = busy; OnPropertyChanged(nameof(IsBusy)); }
    private void SetMessage(string key, bool error = false) {
        _messageKey = key; _isError = error;
        OnPropertyChanged(nameof(MessageKey)); OnPropertyChanged(nameof(IsError));
    }

    internal const int MaxPreviewBytes = 32 * 1024 * 1024;
    private bool _isBusy;
    private string _messageKey = string.Empty;
    private bool _isError;
}
