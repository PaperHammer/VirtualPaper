using OpenCvSharp;

namespace VirtualPaper.ML.SuperResolution.Interfaces {
    public interface ISuperResolution : IDisposable {
        string ModelPath { get; }
        
        void LoadModel(string? path = null);
        /// <summary>借用输入，返回由调用方释放的新 BGR 帧</summary>
        Mat Run(Mat input, uint targetWidth, uint targetHeight, CancellationToken ct = default);
        string RunAndSave(
            string inputImagePath,
            string outputFilePath,
            uint targetWidth,
            uint targetHeight,
            CancellationToken ct = default);
    }
}
