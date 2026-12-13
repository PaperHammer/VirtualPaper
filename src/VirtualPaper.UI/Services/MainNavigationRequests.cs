using System;

namespace VirtualPaper.UI.Services;

internal readonly record struct MainNavigationRequest(Type? Page, bool IsBack = false) {
    // 返回目标在执行时从历史解析，不在排队时固定到旧页面
    internal static MainNavigationRequest Back => new(null, true);
}

// 所有入口在 UI 线程提交；一个处理者、一个待处理槽，新请求替换尚未执行的旧请求
internal sealed class MainNavigationRequests {
    internal bool IsProcessing { get; private set; }
    internal bool IsStopped { get; private set; }

    // true 表示首次待处理，需要发起处理；已有待处理请求或正在执行时只替换目标
    internal bool Submit(MainNavigationRequest request) {
        if (IsStopped) return false;
        if (!request.IsBack) ArgumentNullException.ThrowIfNull(request.Page);
        bool needsProcessing = !IsProcessing && _pending == null;
        _pending = request;
        return needsProcessing;
    }

    internal bool TryTake(out MainNavigationRequest request) {
        if (_pending is not { } pending) { request = default; return false; }
        IsProcessing = true;
        request = pending;
        _pending = null;
        return true;
    }

    internal void Complete() => IsProcessing = false;

    internal void Stop() {
        IsStopped = true;
        _pending = null;
    }

    private MainNavigationRequest? _pending;
}
