using System.ComponentModel;
using System.Text.Json.Serialization;

namespace VirtualPaper.Common {
    #region for App
    public enum AppParallaxRulesEnum {
        Pause,
        KeepRun,
    }

    public enum AppWpRunRulesEnum {
        Silence,
        Pause,
        KeepRun,
    }

    public enum AppTheme {
        Auto,
        Light,
        Dark,
    }

    public enum AppSystemBackdrop {
        Default,
        Mica,
        Acrylic
    }

    public enum ScrEffect {
        [Description("None")]
        None,
        [Description("Bubble")]
        Bubble,
        [Description("Stardust")]
        Stardust,
        [Description("Snow")]
        Snow,
        [Description("Rain")]
        Rain,
        [Description("Fireflies")]
        Fireflies,
        [Description("Bokeh")]
        Bokeh,
        [Description("Meteors")]
        Meteors,
    }
    #endregion

    #region play utils
    public enum PlaybackMode {
        Normal,
        Loop,
    }

    public enum PlaybackStatus {
        [Description("All Wallpapers Silence")]
        Silence,
        [Description("All Wallpapers Paused")]
        Paused,
        [Description("Normal")]
        Play
    }

    public enum StatuMechanismEnum {
        Per,
        All
    }

    /// <summary>
    /// Similar to <see href="https://docs.microsoft.com/en-us/dotnet/api/system.windows.media.stretch?view=netcore-3.1">System.Media.Stretch</see>
    /// </summary>
    public enum WallpaperScaler {
        none,
        fill,
        uniform,
        uniformFill,
        auto
    }
    #endregion 

    #region input
    public enum InputForwardMode {
        off,
        mouse,
        mousekeyboard,
    }
    #endregion

    #region screen settings
    public enum WallpaperArrangement {
        /// <summary>
        /// 各显示器独立显示
        /// </summary>
        [Description("Per Display")]
        Per,
        /// <summary>
        /// 复制主显示器壁纸
        /// </summary>
        [Description("Same wp for All Display(s)")]
        Duplicate,
        /// <summary>
        /// 同一壁纸跨越多个显示器
        /// </summary>
        [Description("Expand Across All Display(s)")]
        Expand,
    }
    #endregion

    #region type
    [JsonConverter(typeof(FileTypeJsonConverter))]
    public enum FileType {
        FUnknown,
        FImage,
        FGif,
        FVideo,
        FDesign,
        FWebDesign,
        FImageAI,
        FWebZip,
    }

    public sealed class FileTypeJsonConverter : JsonConverter<FileType> {
        public override FileType Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) {
            var str = reader.GetString();
            if (str != null && Enum.TryParse<FileType>(str, ignoreCase: true, out var result)) {
                return result;
            }
            return FileType.FUnknown;
        }

        public override void Write(System.Text.Json.Utf8JsonWriter writer, FileType value, System.Text.Json.JsonSerializerOptions options) {
            writer.WriteStringValue(value.ToString());
        }
    }

    public enum RuntimeType {
        RUnknown,
        RImage,
        RImage3D,
        RVideo,
        RWeb,
    }

    public enum WallpaperCreateType {
        None,
        Img,
        DepthImg,
    }

    public enum ObjectFit {
        Fill,
        Contain,
        Cover,
        None,
        ScaleDown
    }

    public enum ProjectType {
        PUnknown,
        P_StaticImage,
        P_WebBackdrop,
    }

    public enum ObjectLifetime {
        Singleton,
        Scoped,
        Transient,
    }

    public enum DialogResult {
        None,
        Primary,
        Secondary
    }

    public static class FileExtension {
        public const string FE_Design = ".vpd";
        public const string FE_WebDesign = ".vpw";
    }

    public enum PluginName {
        UI,
        PlayerWeb,
        ScrSaver,
        ML,
        Shaders
    }
    #endregion    

    #region common
    public enum VisualStates {
        Normal,
        Selected,
        UnSelected,
        PointerOver,
        DragOver,
    }

    public enum ProcRun {
        WarmUp
    }
    #endregion

    #region costumise
    // Values are persisted as dropdown indexes and shared with atmosphere.js.
    public enum AtmosphereEffect {
        None = 0,
        Stardust = 1,
        Snow = 2,
        Fireflies = 3,
        Meteor = 4,
        Rain = 5,
        Petals = 6,
        Bokeh = 7,
        Fog = 8,
        LightShafts = 9,
        Spectrum = 10, // 仅用于识别早期配置，频谱现在由独立开关控制
    }

    public class UniverseCostumise {
        [JsonPropertyOrder(1)]
        public Saturation Saturation { get; }

        [JsonPropertyOrder(2)]
        public Hue Hue { get; }

        [JsonPropertyOrder(3)]
        public Brightness Brightness { get; }

        [JsonPropertyOrder(4)]
        public Contrast Contrast { get; }

        [JsonPropertyOrder(5)]
        public TimePerception TimeAtmoPerception { get; }

        [JsonPropertyOrder(14)]
        public AtmospherePreset Atmosphere { get; } = new();

        [JsonPropertyOrder(15)]
        public AtmosphereStyleProperty AtmosphereStyle { get; } = new();

        [JsonPropertyOrder(16)]
        public AtmosphereIntensity AtmosphereIntensity { get; } = new();

        [JsonPropertyOrder(17)]
        public AtmosphereMusicReactive AtmosphereMusicReactive { get; } = new();

        [JsonPropertyOrder(18)]
        public SpectrumPositionProperty SpectrumPosition { get; } = new();
        [JsonPropertyOrder(19)]
        public SpectrumSizeProperty SpectrumSize { get; } = new();
        [JsonPropertyOrder(20)]
        public SpectrumColorProperty SpectrumColor { get; } = new();
        [JsonPropertyOrder(21)]
        public SpectrumSensitivityProperty SpectrumSensitivity { get; } = new();

        [JsonPropertyOrder(22)]
        public SpectrumEnabledProperty SpectrumEnabled { get; } = new();
        [JsonPropertyOrder(23)]
        public SpectrumStyleProperty SpectrumStyle { get; } = new();
        [JsonPropertyOrder(24)]
        public SpectrumIntensityProperty SpectrumIntensity { get; } = new();

        public UniverseCostumise() {
            Saturation = new();
            Hue = new();
            Brightness = new();
            Contrast = new();
            TimeAtmoPerception = new();

            _properties = new Dictionary<string, dynamic> {
                { nameof(Saturation), Saturation },
                { nameof(Hue), Hue },
                { nameof(Brightness), Brightness },
                { nameof(Contrast), Contrast },
                { nameof(TimeAtmoPerception), TimeAtmoPerception },
                { nameof(Atmosphere), Atmosphere },
                { nameof(AtmosphereStyle), AtmosphereStyle },
                { nameof(AtmosphereIntensity), AtmosphereIntensity },
                { nameof(AtmosphereMusicReactive), AtmosphereMusicReactive },
                { nameof(SpectrumPosition), SpectrumPosition },
                { nameof(SpectrumSize), SpectrumSize },
                { nameof(SpectrumColor), SpectrumColor },
                { nameof(SpectrumSensitivity), SpectrumSensitivity },
                { nameof(SpectrumEnabled), SpectrumEnabled },
                { nameof(SpectrumStyle), SpectrumStyle },
                { nameof(SpectrumIntensity), SpectrumIntensity },
            };
        }

        public void ModifyPropertyValue<T>(string propertyName, T value) {
            if (_properties.TryGetValue(propertyName, out dynamic? property)) {
                if (typeof(T) == typeof(bool)) {
                    property.Value = value;
                }
                else if (value >= property.Min && value <= property.Max) {
                    property.Value = value;
                }
                else {
                    throw new ArgumentOutOfRangeException(nameof(value), $"The value must be between {property.Min} and {property.Max} for the {propertyName} property.");
                }
            }
            else {
                throw new ArgumentException($"Invalid property name: {propertyName}");
            }
        }

        protected readonly Dictionary<string, dynamic> _properties;
    }

    [JsonSerializable(typeof(PictureAndGifCostumise))]
    public partial class PictureAndGifCostumiseContext : JsonSerializerContext { }
    public class PictureAndGifCostumise : UniverseCostumise {
        [JsonPropertyOrder(6)]
        public Scaling Scaling { get; }

        [JsonPropertyOrder(7)]
        public Parallax Parallax { get; }

        public PictureAndGifCostumise() {
            Scaling = new();
            Parallax = new();

            _properties[nameof(Parallax)] = Parallax;
            _properties[nameof(Scaling)] = Scaling;
        }
    }

    [JsonSerializable(typeof(VideoCostumize))]
    public partial class VideoCostumizeContext : JsonSerializerContext { }
    public class VideoCostumize : UniverseCostumise {
        [JsonPropertyOrder(8)]
        public Speed Speed { get; }

        [JsonPropertyOrder(9)]
        public Volume Volume { get; }

        [JsonPropertyOrder(10)]
        public Scaling Scaling { get; }

        [JsonPropertyOrder(11)]
        public Parallax Parallax { get; }

        public VideoCostumize() {
            Speed = new();
            Volume = new();
            Parallax = new();
            Scaling = new();

            _properties[nameof(Speed)] = Speed;
            _properties[nameof(Volume)] = Volume;
            _properties[nameof(Parallax)] = Parallax;
            _properties[nameof(Scaling)] = Scaling;
        }
    }

    [JsonSerializable(typeof(Picture3DCostumize))]
    public partial class Picture3DCostumizeContext : JsonSerializerContext { }
    public class Picture3DCostumize : UniverseCostumise {
        [JsonPropertyOrder(12)]
        public Scaling Scaling { get; }

        [JsonPropertyOrder(13)]
        public Parallax Parallax { get; }

        [JsonPropertyOrder(17)]
        public ParallaxStrength ParallaxStrength { get; } = new();

        [JsonPropertyOrder(18)]
        public ParallaxAutoDrift ParallaxAutoDrift { get; } = new();

        [JsonPropertyOrder(19)]
        public DepthOfField DepthOfField { get; } = new();

        [JsonPropertyOrder(20)]
        public DepthOfFieldStrength DepthOfFieldStrength { get; } = new();

        [JsonPropertyOrder(21)]
        public DepthOfFieldFocus DepthOfFieldFocus { get; } = new();

        [JsonPropertyOrder(22)]
        public DepthOfFieldRange DepthOfFieldRange { get; } = new();

        public Picture3DCostumize() {
            Scaling = new();
            Parallax = new();

            _properties[nameof(Scaling)] = Scaling;
            _properties[nameof(Parallax)] = Parallax;
            _properties[nameof(ParallaxStrength)] = ParallaxStrength;
            _properties[nameof(ParallaxAutoDrift)] = ParallaxAutoDrift;
            _properties[nameof(DepthOfField)] = DepthOfField;
            _properties[nameof(DepthOfFieldStrength)] = DepthOfFieldStrength;
            _properties[nameof(DepthOfFieldFocus)] = DepthOfFieldFocus;
            _properties[nameof(DepthOfFieldRange)] = DepthOfFieldRange;
        }
    }

    [JsonSerializable(typeof(WebCostumize))]
    public partial class WebCostumizeContext : JsonSerializerContext { }
    public class WebCostumize : UniverseCostumise {
        public WebCostumize() {
        }
    }

    //public class Saturation {
    //    public string Type { get; init; } = "Slider";
    //    public string Text { get; init; } = "Saturation";

    //    private double val = 1;
    //    public double Value {
    //        get => val;
    //        set => val = (value < 0 || value > 10) ? 1 : value;
    //    }

    //    public double Max { get; init; } = 10;
    //    public double Min { get; init; } = 0;
    //    public double Step { get; init; } = 0.1;
    //}

    //public class Hue {
    //    public string Type { get; init; } = "Slider";
    //    public string Text { get; init; } = "Hue";

    //    private double val = 0;
    //    public double Value {
    //        get => val;
    //        set => val = Math.Min(359, Math.Max(0, value));
    //    }

    //    public double Max { get; init; } = 359;
    //    public double Min { get; init; } = 0;
    //    public int Step { get; init; } = 1;
    //}

    //public class Brightness {
    //    public string Type { get; init; } = "Slider";
    //    public string Text { get; init; } = "Brightness";

    //    private double val = 1;
    //    public double Value {
    //        get => val;
    //        set => val = (value < 0 || value > 2) ? 1 : value;
    //    }

    //    public double Max { get; init; } = 2;
    //    public double Min { get; init; } = 0;
    //    public double Step { get; init; } = 0.1;
    //}

    //public class Contrast {
    //    public string Type { get; init; } = "Slider";
    //    public string Text { get; init; } = "Contrast";

    //    private double val = 1;
    //    public double Value {
    //        get => val;
    //        set => val = (value < 0 || value > 10) ? 1 : value;
    //    }

    //    public double Max { get; init; } = 10;
    //    public double Min { get; init; } = 0;
    //    public double Step { get; init; } = 0.1;
    //}

    public class Saturation : SliderProperty<double> {
        public override string Text { get; } = "Saturation";
        public override double Max { get; } = 10;
        public override double Min { get; } = 0;
        public override double DefaultValue { get; } = 1;
        public double Step { get; init; } = 0.1;
    }

    public class Brightness : SliderProperty<double> {
        public override string Text { get; } = "Brightness";
        public override double Max { get; } = 2;
        public override double Min { get; } = 0;
        public override double DefaultValue { get; } = 1;
        public double Step { get; init; } = 0.1;
    }

    public class Contrast : SliderProperty<double> {
        public override string Text { get; } = "Contrast";
        public override double Max { get; } = 10;
        public override double Min { get; } = 0;
        public override double DefaultValue { get; } = 1;
        public double Step { get; init; } = 0.1;
    }

    public class Speed : SliderProperty<double> {
        public override string Text { get; } = "Speed";
        public override double Max { get; } = 5;
        public override double Min { get; } = 0.25;
        public override double DefaultValue { get; } = 1;
        public double Step { get; init; } = 0.05;
    }

    public class Volume : SliderProperty<double> {
        public override string Text { get; } = "Volume";
        public override double Max { get; } = 1;
        public override double Min { get; } = 0;
        public override double DefaultValue { get; } = 0.8;
        public double Step { get; init; } = 0.1;
    }

    public class Hue : SliderProperty<int> {
        public override string Text { get; } = "Hue";
        public override int Max { get; } = 359;
        public override int Min { get; } = 0;
        public override int DefaultValue { get; } = 0;
        public int Step { get; init; } = 1;
    }

    public class Scaling {
        public string Type { get; init; } = "Dropdown";
        public string Text { get; init; } = "Scale_Way";

        public int Min => 0;
        public int Max => 4;

        private int val = 0;
        public int Value {
            get => val;
            set => val = Math.Clamp(value, Min, Max);
        }

        public List<string> Items { get; init; } = ["Fill", "Contain", "Cover", "None", "Scale-Down"];
        public string Help { get; init; } = "Effect_Help_Scaling";
    }

    public class AtmospherePreset {
        public string Type { get; init; } = "Dropdown";
        public string Text { get; init; } = "Atmosphere";
        public int Min => (int)AtmosphereEffect.None;
        public int Max => (int)AtmosphereEffect.LightShafts;
        private int _value;
        public int Value {
            get => _value;
            set => _value = Enum.IsDefined(typeof(AtmosphereEffect), value) ? value : Min;
        }
        public List<string> Items { get; init; } = ["None", "Stardust", "Snow", "Fireflies", "Meteor", "Rain", "Petals", "Bokeh", "Fog", "LightShafts"];
    }

    public class AtmosphereStyleProperty {
        public string Type { get; init; } = "Dropdown";
        public string Text { get; init; } = "AtmosphereStyle";
        public int Min => 0;
        public int Max => 1;
        private int _value;
        public int Value {
            get => _value;
            set => _value = Math.Clamp(value, Min, Max);
        }
        public List<string> Items { get; init; } = [];

        // Item indexes remain stable while the labels follow the selected effect.
        public static string[] GetItems(AtmosphereEffect effect) => effect switch {
            AtmosphereEffect.Stardust => ["Dust", "Stars"],
            AtmosphereEffect.Snow => ["SnowDots", "Snowflakes"],
            AtmosphereEffect.Fireflies => ["WarmFireflies", "BlueFireflies"],
            AtmosphereEffect.Meteor => ["ShootingStars", "Comets"],
            AtmosphereEffect.Rain => ["Drizzle", "Downpour"],
            AtmosphereEffect.Petals => ["CherryBlossoms", "RosePetals"],
            AtmosphereEffect.Bokeh => ["SoftLights", "Bubbles"],
            AtmosphereEffect.Fog => ["LightMist", "CoolMist"],
            AtmosphereEffect.LightShafts => ["MorningLight", "Moonlight"],
            AtmosphereEffect.Spectrum => ["LinearSpectrum", "CircularSpectrum"],
            _ => [],
        };
    }

    public class AtmosphereMusicReactive {
        public string Type { get; init; } = "CheckBox";
        public string Text { get; init; } = "AtmosphereMusicReactive";
        public string Help { get; init; } = Constants.I18n.Effect_Help_AtmosphereMusicReactive;
        public bool Value { get; set; }
    }

    public class AtmosphereIntensity : SliderProperty<int> {
        public override string Text => "AtmosphereIntensity";
        public override int Min => 0;
        public override int Max => 100;
        public override int DefaultValue => 50;
        public int Step { get; init; } = 1;
    }

    public class SpectrumPositionProperty {
        public string Type { get; init; } = "Dropdown";
        public string Text { get; init; } = "SpectrumPosition";
        public int Min => 0;
        public int Max => 2;
        private int _value;
        public int Value { get => _value; set => _value = Math.Clamp(value, Min, Max); }
        public List<string> Items { get; init; } = ["Bottom", "Center", "Top"];
    }

    public class SpectrumEnabledProperty {
        public string Type { get; init; } = "CheckBox";
        public string Text { get; init; } = "SpectrumEnabled";
        public string Help { get; init; } = Constants.I18n.Effect_Help_SpectrumEnabled;
        public bool Value { get; set; }
    }

    public class SpectrumStyleProperty {
        public string Type { get; init; } = "Dropdown";
        public string Text { get; init; } = "SpectrumStyle";
        public int Min => 0;
        public int Max => 7;
        private int _value;
        public int Value { get => _value; set => _value = Math.Clamp(value, Min, Max); }
        public List<string> Items { get; init; } = ["LinearSpectrum", "CircularSpectrum", "WaveSpectrum", "CircularWaveSpectrum", "MediumBarsSpectrum",
            "AuroraSpectrum", "OrbitalSpectrum", "TerrainSpectrum"];
    }

    public class SpectrumIntensityProperty : SliderProperty<int> {
        public override string Text => "SpectrumIntensity";
        public override int Min => 0;
        public override int Max => 100;
        public override int DefaultValue => 50;
        public int Step { get; init; } = 1;
    }

    public class SpectrumColorProperty {
        public string Type { get; init; } = "Dropdown";
        public string Text { get; init; } = "SpectrumColor";
        public int Min => 0;
        public int Max => 7;
        private int _value;
        public int Value { get => _value; set => _value = Math.Clamp(value, Min, Max); }
        public List<string> Items { get; init; } = ["Ice", "Violet", "Warm", "White", "Cool", "Pink", "Red", "Rainbow"];
    }

    public class SpectrumSizeProperty : SliderProperty<int> {
        public override string Text => "SpectrumSize";
        public override int Min => 20;
        public override int Max => 100;
        public override int DefaultValue => 60;
        public int Step { get; init; } = 1;
    }

    public class SpectrumSensitivityProperty : SliderProperty<int> {
        public override string Text => "SpectrumSensitivity";
        public override int Min => 0;
        public override int Max => 200;
        public override int DefaultValue => 100;
        public int Step { get; init; } = 1;
    }

    public class Parallax {
        public string Type { get; init; } = "CheckBox";
        public string Text { get; init; } = "Parallax";
        public bool Value { get; set; } = false;
        public string Help { get; init; } = "Effect_Help_Parallax";
    }

    public class ParallaxStrength {
        public string Type { get; init; } = "Dropdown";
        public string Text { get; init; } = "ParallaxStrength";
        public int Min => 0;
        public int Max => 2;
        private int _value = 1;
        public int Value {
            get => _value;
            set => _value = Math.Clamp(value, Min, Max);
        }
        public List<string> Items { get; init; } = ["Gentle", "Standard", "Strong"];
    }

    public class ParallaxAutoDrift {
        public string Type { get; init; } = "CheckBox";
        public string Text { get; init; } = "ParallaxAutoDrift";
        public bool Value { get; set; } = false;
        public string Help { get; init; } = "Effect_Help_ParallaxAutoDrift";
    }

    public class DepthOfField {
        public string Type { get; init; } = "CheckBox";
        public string Text { get; init; } = "DepthOfField";
        public bool Value { get; set; } = false;
        public string Help { get; init; } = "Effect_Help_DepthOfField";
    }

    public class DepthOfFieldStrength : SliderProperty<int> {
        public override string Text => "DepthOfFieldStrength";
        public override int Min => 0;
        public override int Max => 100;
        public override int DefaultValue => 40;
        public int Step => 1;
    }

    public class DepthOfFieldFocus : SliderProperty<int> {
        public override string Text => "DepthOfFieldFocus";
        public override int Min => 0;
        public override int Max => 100;
        public override int DefaultValue => 75;
        public int Step => 1;
        public string Help => "Effect_Help_DepthOfFieldFocus";
    }

    public class DepthOfFieldRange : SliderProperty<int> {
        public const int Minimum = 1, Maximum = 30;
        public override string Text => "DepthOfFieldRange";
        public override int Min => Minimum;
        public override int Max => Maximum;
        public override int DefaultValue => 10;
        public int Step => 1;
        public string Help => "Effect_Help_DepthOfFieldRange";
    }

    //public class Speed {
    //    public string Type { get; init; } = "Slider";
    //    public string Text { get; init; } = "Speed";

    //    private double val = 1;
    //    public double Value {
    //        get => val;
    //        set => val = (value < 0.25 || value > 5) ? 1 : value;
    //    }

    //    public double Max { get; init; } = 5;
    //    public double Min { get; init; } = 0.25;
    //    public double Step { get; init; } = 0.05;
    //}

    //public class Volume {
    //    public string Type { get; init; } = "Slider";
    //    public string Text { get; init; } = "Volume";

    //    private double val = 0.8;
    //    public double Value {
    //        get => val;
    //        set => val = (value < 0 || value > 1) ? 0.8 : value;
    //    }

    //    public double Max { get; init; } = 1;
    //    public double Min { get; init; } = 0;
    //    public double Step { get; init; } = 0.01;
    //}

    public class TimePerception {
        public string Type { get; init; } = "CheckBox";
        public string Text { get; init; } = "Time_Perception";
        public bool Value { get; set; } = false;
        public string Help { get; init; } = "Effect_Help_TimeAtmospherePerception";
    }

    public abstract class SliderProperty<T> where T : IComparable<T> {
        public string Type { get; init; } = "Slider";
        public abstract string Text { get; }
        public abstract T Max { get; }
        public abstract T Min { get; }
        public abstract T DefaultValue { get; }

        private T _val;
        public T Value {
            get => _val;
            set => _val = (value.CompareTo(Min) < 0 || value.CompareTo(Max) > 0)
                ? DefaultValue
                : value;
        }

        protected SliderProperty() => _val = DefaultValue;
    }
    #endregion
}
