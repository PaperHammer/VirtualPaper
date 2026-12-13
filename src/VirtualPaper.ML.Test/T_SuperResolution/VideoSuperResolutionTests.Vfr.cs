using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using OpenCvSharp;
using VirtualPaper.ML.SuperResolution.Video;
using VirtualPaper.ML.SuperResolution.Video.Readers;

namespace VirtualPaper.ML.Test.T_SuperResolution;

public partial class VideoSuperResolutionTests {
    [TestMethod]
    public async Task CoarseContainerClock_DoesNotAdvanceFramesEarlyWhenDoublingFps() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = Path.Combine(_root, "coarse-clock.avi"), output = Path.Combine(_root, "coarse-enhanced.avi");
        using (var writer = new VideoWriter(source, VideoCaptureAPIs.FFMPEG, FourCC.FromString("MJPG"), 30, new Size(160, 120))) {
            Assert.IsTrue(writer.IsOpened());
            for (int i = 0; i < 3; i++) {
                using var frame = new Mat(120, 160, MatType.CV_8UC3, i == 1 ? new Scalar(230, 0, 0) : new Scalar(0, 0, 230));
                writer.Write(frame);
            }
        }
        await _video.RunAsync(null, source, output, 160, 120, outputFrameRate: 60, token: timeout.Token);
        using var video = new VideoCapture(output); using var decoded = new Mat();
        var blue = new List<bool>();
        while (video.Read(decoded) && !decoded.Empty()) { var mean = Cv2.Mean(decoded); blue.Add(mean.Val0 > mean.Val2); }
        CollectionAssert.AreEqual(new[] { false, false, true, true, false, false }, blue);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TimedReader_EarlyStopOrCancellation_ReleasesBothProcessesAndSource(bool cancel) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = await CreateVariableRateVideoAsync(timeout.Token);
        var info = await _video.ValidateSourceAsync(source, timeout.Token);
        using (var frames = new FfmpegVideoReader().OpenFrames(source, info, includeTimings: true)) {
            using var frame = new Mat();
            Assert.IsTrue(frames.Read(frame, timeout.Token));
            if (cancel) {
                using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
                Assert.Throws<OperationCanceledException>(() => frames.Read(frame, cancelled.Token));
            }
        }
        using (File.Open(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public async Task VariableFrameRate_PreservesSceneTimeDurationAndAudio(bool softwareOnly, bool audio) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        string source = await CreateVariableRateVideoAsync(timeout.Token);
        if (audio) {
            string withAudio = Path.Combine(_root, "vfr-audio.mp4");
            string original = await CreateVideoAsync(true, timeout.Token);
            await RunMediaToolAsync(["-i", source, "-i", original, "-map", "0:v:0", "-map", "1:a:0", "-c", "copy", withAudio], timeout.Token);
            source = withAudio;
        }
        var before = SHA256.HashData(File.ReadAllBytes(source));
        var pipeline = new VideoEnhancementPipeline(allowHardwareAcceleration: !softwareOnly);
        var info = await pipeline.ValidateSourceAsync(source, timeout.Token);
        Assert.AreEqual(18, info.FrameCount);
        Assert.AreEqual(.9, info.Duration.TotalSeconds, .002);
        using (var frames = new FfmpegVideoReader().OpenFrames(source, info, includeTimings: true)) {
            using var frame = new Mat(); int index = 0;
            while (frames.Read(frame, timeout.Token)) {
                double expected = index < 9 ? index / 15d : .6 + (index - 9) / 30d;
                Assert.AreEqual(expected, frames.Timing.Position, .000002);
                index++;
            }
            Assert.AreEqual(18, index);
        }
        string output = Path.Combine(_root, "vfr-enhanced.mp4");
        using var model = new ResizeModel();
        await pipeline.RunAsync(model, source, output, 320, 240, outputFrameRate: 30, sourceInfo: info, token: timeout.Token);
        var result = await pipeline.ValidateSourceAsync(output, timeout.Token);
        Assert.AreEqual(27, result.FrameCount); Assert.AreEqual(.9, result.Duration.TotalSeconds, .002);
        Assert.AreEqual(audio, result.HasAudio);
        using (var video = new VideoCapture(output)) {
            using var frame = new Mat(); int index = 0, firstBlue = -1;
            while (video.Read(frame) && !frame.Empty()) {
                var mean = Cv2.Mean(frame);
                if (firstBlue < 0 && mean.Val0 > mean.Val2 + 100) firstBlue = index;
                index++;
            }
            Assert.AreEqual(27, index);
            Assert.AreEqual(18, firstBlue, "The cut must remain at 0.6 seconds instead of moving with the average FPS.");
        }
        CollectionAssert.AreEqual(before, SHA256.HashData(File.ReadAllBytes(source)));
        using (File.Open(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    // 只调整测试 MP4 的采样时间表：前九帧 15 FPS，后九帧 30 FPS
    // moov 位于 mdat 之后，因此扩展 stts 不改变任何媒体块偏移；无需另带完整 FFmpeg 或二进制夹具
    private async Task<string> CreateVariableRateVideoAsync(CancellationToken token) {
        string original = Path.Combine(_root, "cfr.mp4"), remux = Path.Combine(_root, "cfr-remux.mp4"), source = Path.Combine(_root, "vfr.mp4");
        using (var writer = new VideoWriter(original, VideoCaptureAPIs.MSMF, FourCC.FromString("H264"), 30, new Size(160, 120))) {
            Assert.IsTrue(writer.IsOpened());
            for (int i = 0; i < 18; i++) {
                using var frame = new Mat(120, 160, MatType.CV_8UC3, i < 9 ? new Scalar(0, 0, 230) : new Scalar(230, 0, 0));
                writer.Write(frame);
            }
        }
        await RunMediaToolAsync(["-i", original, "-map", "0:v:0", "-c:v", "libx264", "-bf", "0", "-video_track_timescale", "30000", remux], token);
        byte[] bytes = File.ReadAllBytes(remux);
        int moov = FindAtom(bytes, "moov"), mdat = FindAtom(bytes, "mdat");
        Assert.IsGreaterThan(mdat, moov);
        Assert.AreEqual(bytes.Length, moov + Read32(bytes, moov));
        byte[] movie = bytes[moov..];
        int header = FindAtom(movie.AsSpan(8).ToArray(), "mvhd") + 8;
        int movieScale = Read32(movie, header + 20);
        File.WriteAllBytes(source, [.. bytes.AsSpan(0, moov), .. Rewrite(movie)]);
        return source;

        byte[] Rewrite(byte[] atom) {
            string type = Encoding.ASCII.GetString(atom, 4, 4);
            if (type is "moov" or "trak" or "mdia" or "minf" or "stbl" or "edts") {
                using var result = new MemoryStream(); result.Write(atom.AsSpan(0, 8));
                for (int offset = 8; offset < atom.Length;) {
                    int size = Read32(atom, offset); result.Write(Rewrite(atom[offset..(offset + size)])); offset += size;
                }
                atom = result.ToArray(); Write32(atom, 0, atom.Length);
            }
            else if (type == "stts") {
                Assert.AreEqual(1, Read32(atom, 12)); Assert.AreEqual(18, Read32(atom, 16)); Assert.AreEqual(1000, Read32(atom, 20));
                atom = [.. atom.AsSpan(0, 16), .. new byte[16]];
                Write32(atom, 0, 32); Write32(atom, 12, 2);
                Write32(atom, 16, 9); Write32(atom, 20, 2000); Write32(atom, 24, 9); Write32(atom, 28, 1000);
            }
            else if (type is "mvhd" or "mdhd") {
                Assert.AreEqual((byte)0, atom[8]); Write32(atom, 24, (int)(Read32(atom, 20) * .9));
            }
            else if (type == "tkhd") { Assert.AreEqual((byte)0, atom[8]); Write32(atom, 28, (int)(movieScale * .9)); }
            else if (type == "elst") {
                Assert.AreEqual((byte)0, atom[8]); Assert.AreEqual(1, Read32(atom, 12));
                Write32(atom, 16, (int)(movieScale * .9));
            }
            return atom;
        }
    }
    private static int FindAtom(byte[] bytes, string type) {
        for (int offset = 0; offset < bytes.Length; offset += Read32(bytes, offset))
            if (Encoding.ASCII.GetString(bytes, offset + 4, 4) == type) return offset;
        throw new InvalidDataException("Missing fixture atom " + type);
    }
    private static int Read32(byte[] bytes, int offset) => checked((int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset, 4)));
    private static void Write32(byte[] bytes, int offset, int value) => BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset, 4), checked((uint)value));
}
