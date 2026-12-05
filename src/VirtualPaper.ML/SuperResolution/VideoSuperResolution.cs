using OpenCvSharp;
using VirtualPaper.ML.SuperResolution.Interfaces;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace VirtualPaper.ML.SuperResolution;

public sealed record VideoResolutionInfo(uint Width, uint Height, double FramesPerSecond, int FrameCount,
    TimeSpan Duration, bool HasAudio);

/// <summary>逐帧复用图像增强模型，通过 Windows 编码 MP4，不缓存整段视频</summary>
public static class VideoSuperResolution {
    public static async Task<VideoResolutionInfo> ReadInfoAsync(string path, string? previewPath = null,
        CancellationToken token = default) {
        if (!Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Video enhancement currently supports MP4 files.");
        var dimensions = await Task.Run(() => {
            token.ThrowIfCancellationRequested();
            using var capture = new VideoCapture(path);
            using var first = new Mat();
            if (!capture.IsOpened() || !capture.Read(first) || first.Empty())
                throw new InvalidDataException("The video could not be read.");
            if (previewPath != null && !first.ImWrite(previewPath)) throw new IOException("The video preview could not be saved.");
            double fps = capture.Fps, count = capture.FrameCount;
            if (!double.IsFinite(fps) || fps <= 0 || !double.IsFinite(count) || count < 1 || count > int.MaxValue)
                throw new InvalidDataException("The video has invalid frame information.");
            return (Width: (uint)first.Width, Height: (uint)first.Height, Fps: fps, Count: (int)count);
        }, token).ConfigureAwait(false);
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask(token).ConfigureAwait(false);
        var clip = await MediaClip.CreateFromFileAsync(file).AsTask(token).ConfigureAwait(false);
        if (clip.OriginalDuration <= TimeSpan.Zero) throw new InvalidDataException("The video duration is invalid.");
        return new(dimensions.Width, dimensions.Height, dimensions.Fps, dimensions.Count,
            clip.OriginalDuration, clip.EmbeddedAudioTracks.Count > 0);
    }

    public static async Task RunAsync(ISuperResolution model, string inputPath, string outputPath,
        uint width, uint height, IProgress<double>? progress = null, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue || width % 2 != 0 || height % 2 != 0)
            throw new ArgumentOutOfRangeException(nameof(width), "MP4 output dimensions must be positive, even numbers.");
        if (Path.GetFullPath(inputPath).Equals(Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase) || File.Exists(outputPath))
            throw new IOException("Video output must be a new file.");
        string directory = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        Directory.CreateDirectory(directory);
        string work = Directory.CreateDirectory(Path.Combine(directory, ".video-" + Guid.NewGuid().ToString("N"))).FullName;
        bool completed = false, ownsOutput = false;
        try {
            var info = await ReadInfoAsync(inputPath, token: token).ConfigureAwait(false);
            string silentPath = Path.Combine(work, "silent.mp4");
            await Task.Run(() => WriteFrames(model, inputPath, silentPath, width, height, info, work, progress, token), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (info.HasAudio) {
                var composition = new MediaComposition();
                var silent = await StorageFile.GetFileFromPathAsync(silentPath).AsTask(token).ConfigureAwait(false);
                composition.Clips.Add(await MediaClip.CreateFromFileAsync(silent).AsTask(token).ConfigureAwait(false));
                var original = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(inputPath)).AsTask(token).ConfigureAwait(false);
                // 背景音轨只接受音频文件，先用系统转码器提取，再与增强后的视频合成
                var workFolder = await StorageFolder.GetFolderFromPathAsync(work).AsTask(token).ConfigureAwait(false);
                var audio = await workFolder.CreateFileAsync("audio.m4a", CreationCollisionOption.FailIfExists).AsTask(token).ConfigureAwait(false);
                var extraction = await new MediaTranscoder().PrepareFileTranscodeAsync(original, audio,
                    MediaEncodingProfile.CreateM4a(AudioEncodingQuality.High)).AsTask(token).ConfigureAwait(false);
                if (!extraction.CanTranscode) throw new NotSupportedException("The video audio could not be decoded.");
                await extraction.TranscodeAsync().AsTask(token).ConfigureAwait(false);
                composition.BackgroundAudioTracks.Add(await BackgroundAudioTrack.CreateFromFileAsync(audio).AsTask(token).ConfigureAwait(false));
                var profile = composition.CreateDefaultEncodingProfile();
                profile.Video.Width = width; profile.Video.Height = height;
                profile.Video.Bitrate = (uint)Math.Clamp(width * (double)height * info.FramesPerSecond * 0.15, 500_000, 100_000_000);
                profile.Audio = AudioEncodingProperties.CreateAac(48000, 2, 192000);
                var outputFolder = await StorageFolder.GetFolderFromPathAsync(directory).AsTask(token).ConfigureAwait(false);
                var output = await outputFolder.CreateFileAsync(Path.GetFileName(outputPath), CreationCollisionOption.FailIfExists).AsTask(token).ConfigureAwait(false);
                ownsOutput = true;
                var reason = await composition.RenderToFileAsync(output, MediaTrimmingPreference.Precise, profile)
                    .AsTask(token).ConfigureAwait(false);
                if (reason != TranscodeFailureReason.None) throw new InvalidDataException($"Video audio could not be preserved: {reason}");
            }
            else { File.Move(silentPath, outputPath); ownsOutput = true; }
            token.ThrowIfCancellationRequested();
            completed = true;
            progress?.Report(100);
        }
        finally {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            if (!completed && ownsOutput && File.Exists(outputPath)) File.Delete(outputPath);
        }
    }

    private static void WriteFrames(ISuperResolution model, string input, string output, uint width, uint height,
        VideoResolutionInfo info, string directory, IProgress<double>? progress, CancellationToken token) {
        using var capture = new VideoCapture(input);
        using var writer = new VideoWriter(output, VideoCaptureAPIs.MSMF, FourCC.FromString("H264"), info.FramesPerSecond, new Size(width, height));
        if (!capture.IsOpened() || !writer.IsOpened()) throw new NotSupportedException("The Windows MP4 encoder is unavailable for this output size.");
        string inputFrame = Path.Combine(directory, "frame.png"), outputFrame = Path.Combine(directory, "enhanced.png");
        using var frame = new Mat();
        int count = 0;
        while (capture.Read(frame) && !frame.Empty()) {
            token.ThrowIfCancellationRequested();
            if ((uint)frame.Width != info.Width || (uint)frame.Height != info.Height)
                throw new InvalidDataException("The video frame dimensions changed during decoding.");
            if (!frame.ImWrite(inputFrame)) throw new IOException("The video frame could not be saved.");
            SuperResolutionPipeline.RunAndSave(model, inputFrame, outputFrame, info.Width, info.Height, width, height, token);
            token.ThrowIfCancellationRequested();
            using var enhanced = Cv2.ImRead(outputFrame);
            if (enhanced.Empty() || enhanced.Width != width || enhanced.Height != height)
                throw new InvalidDataException("The enhanced video frame is invalid.");
            writer.Write(enhanced);
            count++;
            progress?.Report(Math.Min(95, count * 95d / info.FrameCount));
        }
        token.ThrowIfCancellationRequested();
        if (count != info.FrameCount) throw new InvalidDataException("The video ended before all frames could be read.");
    }
}
