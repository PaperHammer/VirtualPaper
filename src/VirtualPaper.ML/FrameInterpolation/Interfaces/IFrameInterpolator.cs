using OpenCvSharp;

namespace VirtualPaper.ML.FrameInterpolation.Interfaces;

public interface IFrameInterpolator : IDisposable {
    void LoadModel(string? path = null);
    /// <summary>生成两帧之间指定时间点的画面；返回的 Mat 由调用方释放</summary>
    Mat Interpolate(Mat before, Mat after, float time, CancellationToken token = default);
}
