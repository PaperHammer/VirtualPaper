using VirtualPaper.ML.Inference;

namespace VirtualPaper.ML.Test.Infrastructure;

internal sealed class ModelProvider<T>(T model) : IInferenceModelProvider<T> where T : class, IDisposable {
    public int Acquisitions { get; private set; }
    public int Releases { get; private set; }
    public bool? LastUseGpu { get; private set; }
    public Task<InferenceModelLease<T>> AcquireAsync(bool useGpu, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        Acquisitions++;
        LastUseGpu = useGpu;
        return Task.FromResult(new InferenceModelLease<T>(model, () => Releases++));
    }
}
