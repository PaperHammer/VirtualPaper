using OpenCvSharp;

namespace VirtualPaper.ML.SuperResolution.Interfaces;

/// <summary>内存帧推理模型，文件处理和模型租约由统一入口管理</summary>
public interface ISuperResolutionModel : IDisposable {
    void LoadModel(string? path = null);
    /// <summary>借用输入，返回由调用方释放的新 BGR 帧</summary>
    Mat Run(Mat input, uint targetWidth, uint targetHeight, CancellationToken ct = default);
}
