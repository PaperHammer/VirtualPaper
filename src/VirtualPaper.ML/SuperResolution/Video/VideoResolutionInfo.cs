using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VirtualPaper.ML.SuperResolution.Video;

public sealed record VideoResolutionInfo(uint Width, uint Height, double FramesPerSecond, int FrameCount, TimeSpan Duration, bool HasAudio) {
    // 容器时间戳存在毫秒量化；最多容忍 1ms，避免 AVI 等以整帧为时钟刻度的容器提前切帧
    internal double TimestampTolerance => Math.Clamp(Ratio(Text(PrimaryVideo, "time_base")) / 2 + 1e-6, 1e-6, .001);
    // 保留原媒体清单，复制与校验直接使用原始轨道、章节和标签，避免重新拼装时遗漏字段
    internal JsonElement Media { get; init; }
    internal int PrimaryVideoIndex { get; init; }
    internal JsonElement[] Streams => Items(Media, "streams");
    internal JsonElement PrimaryVideo => Streams.First(stream => Number(stream, "index") == PrimaryVideoIndex);
    // MOV/MP4 的 text 数据流是章节的载体，由 map_chapters 重建，不能再复制出一份
    internal JsonElement[] CopiedStreams => Streams.Where(stream => Number(stream, "index") != PrimaryVideoIndex
        && !(Items(Media, "chapters").Length > 0 && Text(stream, "codec_type") == "data" && Text(stream, "codec_tag_string") == "text" && Text(stream, "codec_name") == "bin_data")).ToArray();
    // FFmpeg 会按源文件起点归零其他轨道；增强主视频使用相同基准，保留原有音画偏移
    internal double StartOffset => Number(PrimaryVideo, "start_time") - Number(Child(Media, "format"), "start_time");
    internal double PixelAspectRatio {
        get {
            double ratio = Ratio(Text(PrimaryVideo, "sample_aspect_ratio"));
            if (ratio <= 0) ratio = 1;
            double rotation = Items(PrimaryVideo, "side_data_list").Select(side => Number(side, "rotation")).FirstOrDefault();
            return Math.Abs(rotation) % 180 == 90 ? 1 / ratio : ratio;
        }
    }

    internal static VideoResolutionInfo Parse(JsonElement media) {
        var streams = Items(media, "streams");
        var video = streams.FirstOrDefault(stream => Text(stream, "codec_type") == "video" && Number(Child(stream, "disposition"), "attached_pic") == 0);
        if (video.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("The file does not contain a video track.");
        string transfer = Text(video, "color_transfer"), pixels = Text(video, "pix_fmt");
        if (transfer is "smpte2084" or "arib-std-b67" || Number(video, "bits_per_raw_sample") > 8
            || Regex.IsMatch(pixels, @"p(?:9|10|12|14|16)(?:le|be)$|^(?:p0(?:10|12|16)|[rgb]{3}48|(?:rgba|bgra)64|gray(?:9|10|12|14|16))"))
            throw new NotSupportedException("Only 8-bit SDR video enhancement is supported.");
        uint width = checked((uint)Number(video, "width")), height = checked((uint)Number(video, "height"));
        double rotation = Items(video, "side_data_list").Select(side => Number(side, "rotation")).FirstOrDefault();
        if (Math.Abs(rotation) % 180 == 90) (width, height) = (height, width);
        double fps = Ratio(Text(video, "avg_frame_rate"));
        if (fps <= 0) fps = Ratio(Text(video, "r_frame_rate"));
        double duration = Number(video, "duration");
        if (duration <= 0 && TimeSpan.TryParse(Text(Child(video, "tags"), "DURATION"), CultureInfo.InvariantCulture, out var tagged)) duration = tagged.TotalSeconds;
        double reportedDuration = duration > 0 ? duration : Number(Child(media, "format"), "duration");
        // 容器帧数和包数可能包含不输出的帧，处理前的解码统计优先
        double count = Number(video, "nb_read_frames");
        if (count <= 0) count = Number(video, "nb_read_packets");
        if (count <= 0) count = Number(video, "nb_frames");
        if (count <= 0) count = Math.Round(reportedDuration * fps);
        if (width == 0 || height == 0 || !double.IsFinite(fps) || fps <= 0 || !double.IsFinite(count) || count < 1 || count > int.MaxValue)
            throw new InvalidDataException("The video has invalid frame information.");
        return new(width, height, fps, (int)count, TimeSpan.FromSeconds(duration > 0 ? duration : count / fps), streams.Any(stream => Text(stream, "codec_type") == "audio")) {
            Media = media, PrimaryVideoIndex = (int)Number(video, "index")
        };
    }

    // 只用于 ASF／WMV 的猜测帧率校准；采样上限由读取后端控制
    internal VideoResolutionInfo WithPacketTiming(JsonElement sample) {
        // 优先使用展示时间 PTS，缺失时用 DTS；B 帧可能乱序，先按时间排序
        var times = Items(sample, "packets").Select(packet => Text(packet, "pts_time") is { Length: > 0 } pts && pts != "N/A"
            ? Number(packet, "pts_time") : Number(packet, "dts_time")).Distinct().Order().ToArray();
        if (times.Length < 2) return this;
        // 采样序号对时间做线性拟合，序号方差除以协方差得到每秒帧数
        double center = (times.Length - 1) / 2d, mean = times.Average();
        double rate = Enumerable.Range(0, times.Length).Sum(i => (i - center) * (i - center))
            / Enumerable.Range(0, times.Length).Sum(i => (i - center) * (times[i] - mean));
        // 毫秒时间基会量化包时间；用整段采样拟合常见帧率，不受单个间隔的舍入影响
        double[] standard = [24000d / 1001, 24, 25, 30000d / 1001, 30, 50, 60000d / 1001, 60, 120];
        double nearest = standard.MinBy(value => times.Select((time, i) => Math.Pow(time - mean - (i - center) / value, 2)).Sum());
        if (Math.Abs(nearest - rate) / nearest < 0.01) rate = nearest;
        // 原清单已明确给出标准帧率且与采样一致时，保留原值，避免毫秒舍入造成小幅漂移
        if (standard.Any(value => Math.Abs(value - FramesPerSecond) < 0.002) && Math.Abs(FramesPerSecond - rate) / rate < 0.01) rate = FramesPerSecond;
        // 已有实际包数或帧数时不改写；只有按时长估计的数量随帧率重新计算
        int count = Number(PrimaryVideo, "nb_read_frames") > 0 || Number(PrimaryVideo, "nb_read_packets") > 0 || Number(PrimaryVideo, "nb_frames") > 0
            ? FrameCount : Math.Max(1, checked((int)Math.Round(Duration.TotalSeconds * rate)));
        return this with { FramesPerSecond = rate, FrameCount = count };
    }

    /// <summary>主视频按增强目标核对，直接复制的其他轨道与用户元数据按原清单核对</summary>
    internal void ValidateOutput(VideoResolutionInfo output, VideoEncodingOptions options, long frames) {
        if (output.Width != options.Width || output.Height != options.Height || Math.Abs(output.FramesPerSecond - options.FrameRate) > 0.001 || output.FrameCount != frames)
            throw new InvalidDataException($"The enhanced video is incomplete: {output.Width}x{output.Height}, {output.FramesPerSecond:R} fps, {output.FrameCount} frames; expected {options.Width}x{options.Height}, {options.FrameRate:R} fps, {frames} frames.");
        double tolerance = Math.Max(0.1, 1 / options.FrameRate);
        if (Math.Abs(output.Duration.TotalSeconds - frames / options.FrameRate) > tolerance || Math.Abs(PixelAspectRatio - output.PixelAspectRatio) > 0.001)
            throw new InvalidDataException("The enhanced video's duration or pixel aspect ratio changed.");
        foreach (string field in new[] { "color_primaries", "color_transfer", "color_space", "color_range" }) {
            string expectedValue = Text(PrimaryVideo, field);
            if (expectedValue.Length > 0 && expectedValue is not "unknown" and not "gbr" && expectedValue != Text(output.PrimaryVideo, field))
                throw new InvalidDataException("The enhanced video could not preserve color information: " + field);
        }
        // 保持其他轨道的顺序、格式、相对主视频的时间偏移及默认／强制标记
        var expected = CopiedStreams; var actual = output.CopiedStreams;
        if (expected.Length != actual.Length) throw new InvalidDataException("The enhanced video lost media tracks.");
        for (int i = 0; i < expected.Length; i++) {
            foreach (string key in new[] { "codec_type", "codec_name", "sample_rate", "channels", "extradata_hash" })
                if (Text(expected[i], key) != Text(actual[i], key)) throw new InvalidDataException("A copied media track changed format.");
            double duration = Number(expected[i], "duration");
            if (duration > 0 && Math.Abs(duration - Number(actual[i], "duration")) > tolerance) throw new InvalidDataException("A copied media track changed duration.");
            if (Math.Abs(Number(expected[i], "start_time") - Number(PrimaryVideo, "start_time")
                - Number(actual[i], "start_time") + Number(output.PrimaryVideo, "start_time")) > tolerance) throw new InvalidDataException("A copied media track changed synchronization.");
            ValidateTags(Child(expected[i], "tags"), Child(actual[i], "tags"));
            foreach (var flag in Child(expected[i], "disposition").EnumerateObject())
                if (flag.Value.GetInt32() != Number(Child(actual[i], "disposition"), flag.Name)) throw new InvalidDataException("A copied media track changed disposition.");
        }
        // 章节时刻和用户标签不能随重新编码被静默丢弃
        var chapters = Items(Media, "chapters"); var resultChapters = Items(output.Media, "chapters");
        if (chapters.Length != resultChapters.Length) throw new InvalidDataException("The enhanced video lost chapters.");
        for (int i = 0; i < chapters.Length; i++) {
            if (Math.Abs(Number(chapters[i], "start_time") - Number(resultChapters[i], "start_time")) > 0.002
                || Math.Abs(Number(chapters[i], "end_time") - Number(resultChapters[i], "end_time")) > 0.002) throw new InvalidDataException("A chapter changed timing.");
            ValidateTags(Child(chapters[i], "tags"), Child(resultChapters[i], "tags"));
        }
        ValidateTags(Child(Child(Media, "format"), "tags"), Child(Child(output.Media, "format"), "tags"));
    }

    private static void ValidateTags(JsonElement expected, JsonElement actual) {
        if (expected.ValueKind != JsonValueKind.Object) return;
        foreach (var tag in expected.EnumerateObject()) {
            // 封装器重新生成的编码信息不属于用户元数据
            if (tag.Name.ToLowerInvariant() is "encoder" or "software" or "isvbr" or "duration" or "major_brand" or "minor_version" or "compatible_brands") continue;
            if (tag.Value.ToString() != Text(actual, tag.Name)) throw new InvalidDataException("The enhanced video could not preserve metadata: " + tag.Name);
        }
    }

    internal static JsonElement Child(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var child) ? child : default;
    internal static JsonElement[] Items(JsonElement value, string key) => Child(value, key) is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray().ToArray() : [];
    internal static string Text(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object
        ? value.EnumerateObject().FirstOrDefault(item => item.Name.Equals(key, StringComparison.OrdinalIgnoreCase)).Value.ToString() : "";
    internal static double Number(JsonElement value, string key) => double.TryParse(Text(value, key), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : 0;
    private static double Ratio(string text) {
        string[] parts = text.Replace(':', '/').Split('/');
        return parts.Length == 2 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var numerator)
            && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var denominator) && denominator > 0 ? numerator / denominator : 0;
    }
}
