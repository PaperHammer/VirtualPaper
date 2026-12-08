using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using VirtualPaper.ML.Inference;

namespace VirtualPaper.ML.Test.T_Inference;

[TestClass]
[DoNotParallelize]
public class InferenceModelProviderTests {
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EachLeaseOwnsItsModel_AndDisposalDoesNotAffectAnotherTask(bool useGpu) {
        var provider = new InferenceModelProvider<Model>(new(true), policy => new(policy));
        using var first = await provider.AcquireAsync(useGpu);
        using var second = await provider.AcquireAsync(useGpu);
        Assert.AreNotSame(first.Model, second.Model);
        Assert.AreNotSame(first.Model.Policy, second.Model.Policy);
        Parallel.Invoke(first.Dispose, first.Dispose);
        Assert.AreEqual(1, first.Model.DisposeCount);
        Assert.AreEqual(0, second.Model.DisposeCount);
        second.Dispose();
        Assert.AreEqual(1, second.Model.DisposeCount);
        using var next = await provider.AcquireAsync(useGpu);
        Assert.AreNotSame(first.Model, next.Model);
        Assert.AreNotSame(second.Model, next.Model);
    }

    [TestMethod]
    public async Task CpuAndGpuTasks_CanAcquireWithoutWaitingForOtherLeases() {
        var provider = new InferenceModelProvider<Model>(new(true), policy => new(policy));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var cpu = await provider.AcquireAsync(false, timeout.Token);
        using var gpu = await provider.AcquireAsync(true, timeout.Token);
        Assert.AreEqual(InferenceDevicePreference.CpuPreferred, cpu.Model.Policy.Preference);
        Assert.AreEqual(InferenceDevicePreference.GpuPreferred, gpu.Model.Policy.Preference);
        Assert.AreEqual(0, cpu.Model.DisposeCount);
        Assert.AreEqual(0, gpu.Model.DisposeCount);
    }

    [TestMethod]
    public async Task GpuFailure_IsLocalToItsTask_AndDoesNotChangeTheTemplateOrFutureTasks() {
        var policy = new InferenceDevicePolicy(true);
        var provider = new InferenceModelProvider<Model>(policy, selected => new(selected));
        using var first = await provider.AcquireAsync(true);
        first.Model.Policy.DisableGpu();
        Assert.AreEqual(InferenceSelectionReason.GpuFailed, first.Model.Policy.SelectDevice().Reason);
        Assert.AreEqual(InferenceSelectionReason.GpuPreferred, policy.SelectDevice().Reason);
        using var second = await provider.AcquireAsync(true);
        Assert.AreEqual(InferenceSelectionReason.GpuPreferred, second.Model.Policy.SelectDevice().Reason);
        Assert.IsFalse(second.Model.Policy.SelectDevice().IsCpuFallback);
    }

    [TestMethod]
    public async Task DisabledPermission_IsPreservedForEveryIndependentTask() {
        var provider = new InferenceModelProvider<Model>(new(false), policy => new(policy));
        using var requested = await provider.AcquireAsync(true);
        using var cpu = await provider.AcquireAsync(false);
        Assert.AreNotSame(requested.Model, cpu.Model);
        foreach (var model in new[] { requested.Model, cpu.Model }) {
            Assert.AreEqual(InferenceDevice.Cpu, model.Policy.SelectDevice().Device);
            Assert.AreEqual(InferenceSelectionReason.HardwareAccelerationDisabled, model.Policy.SelectDevice().Reason);
        }
    }

    [TestMethod]
    public async Task AlreadyCanceled_DoesNotCreateAModel() {
        int creates = 0;
        var provider = new InferenceModelProvider<Model>(new(true), policy => { creates++; return new(policy); });
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.AcquireAsync(true, cancellation.Token));
        Assert.AreEqual(0, creates);
    }

    [TestMethod]
    public async Task CancellationDuringCreation_DisposesTheUnclaimedModel_AndLeavesOtherTasksUsable() {
        using var cancellation = new CancellationTokenSource();
        var created = new List<Model>();
        var provider = new InferenceModelProvider<Model>(new(true), policy => {
            var model = new Model(policy); created.Add(model);
            if (created.Count == 2) cancellation.Cancel();
            return model;
        });
        using var active = await provider.AcquireAsync(true);
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.AcquireAsync(true, cancellation.Token));
        Assert.AreEqual(0, active.Model.DisposeCount);
        Assert.AreEqual(1, created[1].DisposeCount);
        using var next = await provider.AcquireAsync(true);
        Assert.AreEqual(0, next.Model.DisposeCount);
    }

    [TestMethod]
    public async Task FactoryFailure_DoesNotPoisonAnActiveOrFutureLease() {
        int creates = 0;
        var provider = new InferenceModelProvider<Model>(new(true), policy => {
            if (++creates == 2) throw new IOException("Controlled factory failure.");
            return new(policy);
        });
        using var active = await provider.AcquireAsync(true);
        await Assert.ThrowsAsync<IOException>(() => provider.AcquireAsync(true));
        Assert.AreEqual(0, active.Model.DisposeCount);
        using var next = await provider.AcquireAsync(true);
        Assert.AreNotSame(active.Model, next.Model);
    }

    [TestMethod]
    public async Task SeparateSessions_CanRunWhileAnotherTasksSessionLockIsHeld() {
        // 用真实 CPU Identity 图模拟两个独立会话，GPU 偏好仅开启每会话串行锁，不占用实际 GPU
        var provider = new InferenceModelProvider<NativeModel>(new(true), policy => new(policy));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var first = await provider.AcquireAsync(true, timeout.Token);
        using var second = await provider.AcquireAsync(true, timeout.Token);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = Task.Run(() => first.Model.Session.Execute(() => {
            entered.TrySetResult();
            release.Task.Wait(timeout.Token);
            return 1;
        }, timeout.Token));
        try {
            await entered.Task.WaitAsync(timeout.Token);
            var result = await Task.Run(() => second.Model.Session.Execute(second.Model.RunIdentity, timeout.Token))
                .WaitAsync(timeout.Token);
            CollectionAssert.AreEqual(new[] { 2f, -3f }, result);
            Assert.IsFalse(held.IsCompleted, "The other task must complete without releasing the first session lock.");
        }
        finally { release.TrySetResult(); await held.WaitAsync(timeout.Token); }
    }

    private sealed class Model(InferenceDevicePolicy policy) : IDisposable {
        public InferenceDevicePolicy Policy { get; } = policy;
        public int DisposeCount => Volatile.Read(ref _disposeCount);
        public void Dispose() => Interlocked.Increment(ref _disposeCount);
        private int _disposeCount;
    }

    private sealed class NativeModel : IDisposable {
        public NativeModel(InferenceDevicePolicy policy) {
            Session = new(policy, _ => {
                using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
                return new InferenceSession(OnnxInferenceSessionTests.IdentityModel, options);
            }, _ => { });
        }
        public OnnxInferenceSession Session { get; }
        public float[] RunIdentity() {
            using var options = new RunOptions();
            using var result = Session.Run([NamedOnnxValue.CreateFromTensor("input", new DenseTensor<float>(new[] { 2f, -3f }, new[] { 2 }))], ["output"], options);
            return result.Single().AsTensor<float>().ToArray();
        }
        public void Dispose() => Session.Dispose();
    }
}
