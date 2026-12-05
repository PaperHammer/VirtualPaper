using OpenCvSharp;
using VirtualPaper.ML.SuperResolution;
using VirtualPaper.ML.SuperResolution.Interfaces;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
[DoNotParallelize]
[TestCategory("Integration")]
public class VideoSuperResolutionTests {
    private string _root = null!;
    [TestInitialize]
    public void Setup() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-video-" + Guid.NewGuid().ToString("N"))).FullName;
    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    [DataRow(false, 2)]
    [DataRow(true, 2)]
    [DataRow(false, 8)]
    public async Task Video_PreservesFramesDurationAndAudio(bool audio, int scale) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = await CreateVideoAsync(audio, timeout.Token);
        byte[] original = File.ReadAllBytes(source);
        using var model = new ResizeModel();
        string output = Path.Combine(_root, "result.mp4");
        await VideoSuperResolution.RunAsync(model, source, output, (uint)(320 * scale), (uint)(240 * scale), token: timeout.Token);
        var info = await VideoSuperResolution.ReadInfoAsync(output, token: timeout.Token);
        Assert.AreEqual((uint)(320 * scale), info.Width); Assert.AreEqual((uint)(240 * scale), info.Height);
        Assert.AreEqual(scale == 8 ? 36 : 18, model.Runs); Assert.AreEqual(18, info.FrameCount);
        Assert.AreEqual(30d, info.FramesPerSecond, 0.1);
        Assert.AreEqual(600d, info.Duration.TotalMilliseconds, 150);
        Assert.AreEqual(audio, info.HasAudio);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(source));
        Assert.IsEmpty(Directory.GetDirectories(_root), "Per-frame intermediates must not survive completion.");
    }

    [TestMethod]
    public async Task CancelDuringFrame_DrainsInferenceAndRemovesPartialVideo() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = await CreateVideoAsync(false, timeout.Token);
        using var cancel = new CancellationTokenSource();
        using var model = new ResizeModel { CancelOnRun = cancel };
        string output = Path.Combine(_root, "cancelled.mp4");
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            VideoSuperResolution.RunAsync(model, source, output, 640, 480, token: cancel.Token).WaitAsync(timeout.Token));
        Assert.AreEqual(1, model.Runs);
        Assert.IsFalse(File.Exists(output));
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    public async Task FailedFrame_RemovesPartialVideoAndAllowsRetry() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = await CreateVideoAsync(false, timeout.Token);
        string output = Path.Combine(_root, "retry.mp4");
        using (var broken = new ResizeModel { FailOnRun = 2 })
            await Assert.ThrowsAsync<IOException>(() => VideoSuperResolution.RunAsync(broken, source, output, 640, 480, token: timeout.Token));
        Assert.IsFalse(File.Exists(output));
        Assert.IsEmpty(Directory.GetDirectories(_root));
        using var model = new ResizeModel();
        await VideoSuperResolution.RunAsync(model, source, output, 640, 480, token: timeout.Token);
        Assert.AreEqual(18, model.Runs);
        Assert.AreEqual(640u, (await VideoSuperResolution.ReadInfoAsync(output, token: timeout.Token)).Width);
    }

    [TestMethod]
    public async Task ExistingOutput_IsNeverOverwritten() {
        string output = Path.Combine(_root, "existing.mp4");
        File.WriteAllText(output, "existing");
        using var model = new ResizeModel();
        await Assert.ThrowsAsync<IOException>(() => VideoSuperResolution.RunAsync(model, "missing.mp4", output, 128, 96));
        Assert.AreEqual("existing", File.ReadAllText(output));
        Assert.AreEqual(0, model.Runs);
    }

    private async Task<string> CreateVideoAsync(bool audio, CancellationToken token) {
        string videoPath = Path.Combine(_root, "video.mp4");
        using (var writer = new VideoWriter(videoPath, VideoCaptureAPIs.MSMF, FourCC.FromString("H264"), 30, new Size(320, 240))) {
            Assert.IsTrue(writer.IsOpened(), "Windows must provide an H.264 encoder for the video fixture.");
            for (int i = 0; i < 18; i++) {
                using var image = new Mat(240, 320, MatType.CV_8UC3, new Scalar(30 + i * 5, 70, 150));
                writer.Write(image);
            }
        }
        if (!audio) return videoPath;
        var composition = new MediaComposition();
        composition.Clips.Add(await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(videoPath)).AsTask(token));
        if (audio) {
            string wave = Path.Combine(_root, "audio.wav");
            using (var writer = new BinaryWriter(File.Create(wave))) {
                int samples = 28800;
                writer.Write("RIFF"u8); writer.Write(36 + samples * 2); writer.Write("WAVEfmt "u8);
                writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(48000); writer.Write(96000);
                writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(samples * 2);
                for (int i = 0; i < samples; i++) writer.Write((short)(Math.Sin(i * Math.PI * 2 * 440 / 48000) * 3000));
            }
            composition.BackgroundAudioTracks.Add(await BackgroundAudioTrack.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(wave)).AsTask(token));
        }
        var folder = await StorageFolder.GetFolderFromPathAsync(_root).AsTask(token);
        var output = await folder.CreateFileAsync("source.mp4", CreationCollisionOption.FailIfExists).AsTask(token);
        var profile = composition.CreateDefaultEncodingProfile();
        profile.Video.Width = 320; profile.Video.Height = 240;
        profile.Video.Bitrate = 500000;
        profile.Video.FrameRate.Numerator = 30; profile.Video.FrameRate.Denominator = 1;
        profile.Audio = audio ? AudioEncodingProperties.CreateAac(48000, 2, 192000) : null;
        try {
            Assert.AreEqual(TranscodeFailureReason.None,
                await composition.RenderToFileAsync(output, MediaTrimmingPreference.Precise, profile).AsTask(token));
        }
        catch (System.Runtime.InteropServices.COMException ex) { throw new InvalidOperationException($"Fixture encoding failed: 0x{ex.HResult:X8}", ex); }
        return output.Path;
    }

    private sealed class ResizeModel : ISuperResolution {
        public string ModelPath => "controlled-video-model";
        public int Runs { get; private set; }
        public CancellationTokenSource? CancelOnRun { get; init; }
        public int FailOnRun { get; init; }
        public void LoadModel(string? path = null) { }
        public string RunAndSave(string input, string output, uint width, uint height, CancellationToken ct = default) {
            ct.ThrowIfCancellationRequested(); Runs++;
            if (Runs == FailOnRun) { File.WriteAllText(output, "partial frame"); throw new IOException("Controlled frame failure."); }
            using var source = Cv2.ImRead(input);
            using var resized = new Mat();
            Cv2.Resize(source, resized, new Size(width, height));
            resized.ImWrite(output);
            CancelOnRun?.Cancel();
            return output;
        }
        public void Dispose() { }
    }
}
