using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualPaper.ML.SuperResolution.Video;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
public class VideoResolutionInfoTests {
    [TestMethod]
    public void DecodedFrameCount_TakesPriorityOverContainerAndPacketCounts() {
        var media = Media();
        media["streams"]![0]!["nb_frames"] = "213";
        media["streams"]![0]!["nb_read_packets"] = "213";
        media["streams"]![0]!["nb_read_frames"] = "212";
        media["streams"]![0]!["duration"] = "7.1";
        var info = Parse(media);
        Assert.AreEqual(212, info.FrameCount);
        Assert.IsTrue(VideoEnhancementRules.HasReadExpectedFrames(212, info));
        Assert.IsFalse(VideoEnhancementRules.HasReadExpectedFrames(211, info), "Known decoded counts remain exact, even for one missing frame.");
        Assert.IsFalse(VideoEnhancementRules.HasReadExpectedFrames(213, info));
    }

    [TestMethod]
    public void OutputValidation_AcceptsCompleteTracksChaptersAndMetadata() {
        var info = Parse(Media());
        info.ValidateOutput(Parse(Media()), new(640, 360, 30), 2);
    }

    [TestMethod]
    [DataRow("frames")]
    [DataRow("duration")]
    [DataRow("track")]
    [DataRow("language")]
    [DataRow("flag")]
    [DataRow("codec")]
    [DataRow("chapter")]
    [DataRow("timing")]
    [DataRow("title")]
    [DataRow("color")]
    public void OutputValidation_RejectsIncompleteResults(string change) {
        var original = Parse(Media()); var changed = Media();
        var streams = changed["streams"]!.AsArray();
        switch (change) {
            case "frames": streams[0]!["nb_read_packets"] = "1"; break;
            case "duration": streams[0]!["duration"] = "0.8"; break;
            case "track": streams.RemoveAt(1); break;
            case "language": streams[1]!["tags"]!["language"] = "jpn"; break;
            case "flag": streams[1]!["disposition"]!["default"] = 0; break;
            case "codec": streams[1]!["codec_name"] = "mp3"; break;
            case "chapter": changed["chapters"]!.AsArray().Clear(); break;
            case "timing": changed["chapters"]![0]!["end_time"] = "1.0"; break;
            case "title": changed["format"]!["tags"]!["title"] = "changed"; break;
            case "color": streams[0]!["color_space"] = "smpte170m"; break;
        }
        Assert.Throws<InvalidDataException>(() => original.ValidateOutput(Parse(changed), new(640, 360, 30), 2));
    }

    [TestMethod]
    [DataRow("yuv420p10le", "bt709")]
    [DataRow("gray16le", "bt709")]
    [DataRow("rgba64le", "bt709")]
    [DataRow("yuv420p", "smpte2084")]
    [DataRow("yuv420p", "arib-std-b67")]
    public void UnsupportedPrecisionOrHdr_IsRejectedBeforeFramesAreConverted(string pixels, string transfer) {
        var media = Media(); media["streams"]![0]!["pix_fmt"] = pixels; media["streams"]![0]!["color_transfer"] = transfer;
        Assert.Throws<NotSupportedException>(() => Parse(media));
    }

    [TestMethod]
    public void RotatedVideo_SwapsDimensionsAndPixelAspectRatio() {
        var media = Media(); media["streams"]![0]!["side_data_list"] = JsonNode.Parse("[{\"rotation\":90}]");
        media["streams"]![0]!["sample_aspect_ratio"] = "2:1";
        var info = Parse(media);
        Assert.AreEqual(360u, info.Width); Assert.AreEqual(640u, info.Height); Assert.AreEqual(0.5, info.PixelAspectRatio);
    }

    [TestMethod]
    [DataRow("359/12", 6)]
    [DataRow("60/1", 18)]
    public void AsfPacketTiming_CorrectsGuessedRateWithoutCountingAudioTail(string rate, int count) {
        var media = Media(); media["streams"]![0]!["avg_frame_rate"] = rate;
        media["streams"]![0]!["duration"] = "0.661"; media["streams"]![0]!["nb_read_packets"] = count.ToString();
        using var sample = JsonDocument.Parse("{\"packets\":[{\"dts_time\":\"0\"},{\"dts_time\":\"0.033\"},{\"dts_time\":\"0.067\"},{\"dts_time\":\"0.100\"},{\"dts_time\":\"0.133\"},{\"dts_time\":\"0.167\"}]}");
        var info = Parse(media).WithPacketTiming(sample.RootElement);
        Assert.AreEqual(30d, info.FramesPerSecond, 0.05, "Millisecond ASF timestamps cannot distinguish 30 from 29.97 over a short sample.");
        Assert.AreEqual(count, info.FrameCount);
    }

    private static VideoResolutionInfo Parse(JsonObject node) {
        using var json = JsonDocument.Parse(node.ToJsonString());
        return VideoResolutionInfo.Parse(json.RootElement.Clone());
    }
    private static JsonObject Media() => JsonNode.Parse("""
        {"streams":[
          {"index":0,"codec_type":"video","codec_name":"h264","width":640,"height":360,"avg_frame_rate":"30/1","nb_read_packets":"2","duration":"0.0666667","color_space":"bt709","sample_aspect_ratio":"1:1","disposition":{"default":1}},
          {"index":1,"codec_type":"audio","codec_name":"aac","sample_rate":"48000","channels":2,"duration":"0.0666667","disposition":{"default":1},"tags":{"language":"eng","title":"Original"}}],
          "chapters":[{"start_time":"0","end_time":"0.0666667","tags":{"title":"Chapter"}}],
          "format":{"duration":"0.0666667","tags":{"title":"Example"}}}
        """)!.AsObject();
}
