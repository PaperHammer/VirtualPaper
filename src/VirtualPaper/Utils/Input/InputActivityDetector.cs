namespace VirtualPaper.Utils.Input;

/// <summary>识别有效鼠标活动，仅维护坐标基准，不依赖窗口、系统 API 或计时器</summary>
internal sealed class InputActivityDetector {
    public InputActivityDetector(int movementThreshold = 4) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(movementThreshold);
        _movementThreshold = movementThreshold;
    }

    public void Reset((int X, int Y)? position) => _anchor = position;

    public bool TryAcceptMouseMove(int x, int y) {
        // 抖动不更新基准，小步移动仍可相对同一基准累计；转 long 后相减避免坐标溢出
        if (_anchor is { } anchor
            && Math.Abs((long)x - anchor.X) < _movementThreshold
            && Math.Abs((long)y - anchor.Y) < _movementThreshold) return false;
        _anchor = (x, y);
        return true;
    }

    private readonly int _movementThreshold;
    private (int X, int Y)? _anchor;
}
