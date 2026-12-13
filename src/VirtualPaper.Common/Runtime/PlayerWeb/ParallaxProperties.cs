using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;

namespace VirtualPaper.Common.Runtime.PlayerWeb {
    public static class ParallaxProperties {
        // 临时编辑指令，不属于壁纸或预设的持久化参数
        public const string DepthOfFieldGuide = "DepthOfFieldGuide";
        public const string DepthOfFieldGuideDragging = "DepthOfFieldGuideDragging";
        // Called only for depth-image wallpapers; defaults preserve the previous playback.
        public static void EnsureDepthProperties(JsonObject properties) {
            if (!properties.ContainsKey(nameof(Picture3DCostumize.ParallaxStrength))) {
                properties[nameof(Picture3DCostumize.ParallaxStrength)] = JsonSerializer.SerializeToNode(
                    new ParallaxStrength(), Picture3DCostumizeContext.Default.ParallaxStrength);
            }
            if (!properties.ContainsKey(nameof(Picture3DCostumize.ParallaxAutoDrift))) {
                properties[nameof(Picture3DCostumize.ParallaxAutoDrift)] = JsonSerializer.SerializeToNode(
                    new ParallaxAutoDrift(), Picture3DCostumizeContext.Default.ParallaxAutoDrift);
            }
            // 景深与视差共用深度图；补齐旧配置时默认关闭，不改变原有画面
            if (!properties.ContainsKey(nameof(Picture3DCostumize.DepthOfField))) {
                properties[nameof(Picture3DCostumize.DepthOfField)] = JsonSerializer.SerializeToNode(
                    new DepthOfField(), Picture3DCostumizeContext.Default.DepthOfField);
            }
            if (!properties.ContainsKey(nameof(Picture3DCostumize.DepthOfFieldStrength))) {
                properties[nameof(Picture3DCostumize.DepthOfFieldStrength)] = JsonSerializer.SerializeToNode(
                    new DepthOfFieldStrength(), Picture3DCostumizeContext.Default.DepthOfFieldStrength);
            }
            if (!properties.ContainsKey(nameof(Picture3DCostumize.DepthOfFieldFocus))) {
                properties[nameof(Picture3DCostumize.DepthOfFieldFocus)] = JsonSerializer.SerializeToNode(
                    new DepthOfFieldFocus(), Picture3DCostumizeContext.Default.DepthOfFieldFocus);
            }
            if (!properties.ContainsKey(nameof(Picture3DCostumize.DepthOfFieldRange))) {
                properties[nameof(Picture3DCostumize.DepthOfFieldRange)] = JsonSerializer.SerializeToNode(
                    new DepthOfFieldRange(), Picture3DCostumizeContext.Default.DepthOfFieldRange);
            }
            // 更新已有配置的调节范围；常用值保持不变，过宽的清晰区间收敛到新边界
            if (properties[nameof(Picture3DCostumize.DepthOfFieldRange)] is JsonObject range) {
                range["Min"] = DepthOfFieldRange.Minimum;
                range["Max"] = DepthOfFieldRange.Maximum;
                range["Help"] = "Effect_Help_DepthOfFieldRange";
                if (double.TryParse(range["Value"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) {
                    if (value < DepthOfFieldRange.Minimum) range["Value"] = DepthOfFieldRange.Minimum;
                    else if (value > DepthOfFieldRange.Maximum) range["Value"] = DepthOfFieldRange.Maximum;
                }
            }
        }
    }
}
