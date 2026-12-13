using NAudio.Dsp;
using VirtualPaper.Common.Runtime.Audio;

namespace VirtualPaper.Cores.SystemAudio;

/// <summary>在采集线程复用固定窗口分析频段与起音，不保存或对外传递波形</summary>
internal sealed class AudioSpectrumAnalyzer {
    internal const int WindowSize = 2048;
    private const int HopSize = WindowSize / 2;
    // 特效响应的初始视觉增益，不属于 FFT 或 Hann 窗的数学补偿
    private const double VisualGain = 2.2;

    public AudioFeatures Current { get; private set; }

    public AudioSpectrumAnalyzer(int sampleRate, int channels) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        if (channels is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(channels));
        _sampleRate = sampleRate;
        _samples = new float[channels][];
        for (int channel = 0; channel < channels; channel++) _samples[channel] = new float[WindowSize];
        double windowPower = 0;
        for (int i = 0; i < WindowSize; i++) {
            _window[i] = (float)FastFourierTransform.HannWindow(i, WindowSize);
            windowPower += _window[i] * (double)_window[i];
        }
        _windowMeanSquare = windowPower / WindowSize;
        for (int i = 0; i < _spectrumEdges.Length; i++)
            _spectrumEdges[i] = AudioFeatures.SpectrumMinFrequency * Math.Pow(
                AudioFeatures.SpectrumMaxFrequency / AudioFeatures.SpectrumMinFrequency, i / (double)AudioFeatures.SpectrumBandCount);
    }

    /// <summary>仅发布时复制 32 个频段，已发布快照不受下一次分析或清零影响</summary>
    public float[] GetSpectrum() => (float[])_spectrum.Clone();

    /// <summary>按交错声道输入；各声道分别做 FFT 后合并能量，反相信号不会互相抵消</summary>
    public void AddSample(float sample) {
        _samples[_channel][_position] = sample;
        if (++_channel != _samples.Length) return;
        _channel = 0;
        _position = (_position + 1) % WindowSize;
        _filled = Math.Min(WindowSize, _filled + 1);
        _framesSinceAnalysis++;
        if (_filled == WindowSize && _framesSinceAnalysis >= HopSize) {
            Analyze();
            _framesSinceAnalysis = 0;
        }
    }

    /// <summary>断流、静音或设备变更时清空窗口和历史，保留事件序号以免重复触发</summary>
    public void Reset() {
        if (_filled > 0) {
            foreach (var channel in _samples) Array.Clear(channel);
            Array.Clear(_fft);
            Array.Clear(_powers);
        }
        Array.Clear(_previous);
        Array.Clear(_spectrum);
        _channel = _position = _filled = _framesSinceAnalysis = 0;
        _fluxAverage = 0;
        _sinceOnset = double.PositiveInfinity;
        Current = new(OnsetSequence: _sequence);
    }

    private void Analyze() {
        Array.Clear(_powers);
        // 分别处理多声道
        foreach (var channel in _samples) {
            // Hann 窗乘上采样信号，减轻截断边缘造成的频谱泄漏
            for (int i = 0; i < WindowSize; i++) {
                //_fft 使用复数格式：
                //    - X 是实部，先放入真实的波形振幅。
                //    - Y 是虚部，原始声音采样是实数，所以先设为 0
                _fft[i].X = channel[(_position + i) % WindowSize] * _window[i];
                _fft[i].Y = 0;
            }
            //- true：进行正向变换，从时间域变到频率域。
            //- 11：表示处理 2¹¹ = 2048 个点。
            //- 结果直接写回 _fft。
            //变换后，_fft[i].X、Y 共同描述第 i 个频率格的成分
            FastFourierTransform.FFT(true, 11, _fft);
            // 计算并累加功率
            for (int i = 1; i < _powers.Length; i++) _powers[i] += _fft[i].X * _fft[i].X + _fft[i].Y * _fft[i].Y;
        }
        double bass = 0, mid = 0, treble = 0, flux = 0, energy = 0;
        for (int i = 1; i < _powers.Length; i++) {
            double frequency = i * (double)_sampleRate / WindowSize;
            float power = _powers[i] / _samples.Length;
            float magnitude = MathF.Sqrt(power);
            if (frequency is >= 20 and <= 12000) {
                if (frequency < 250) bass += power;
                else if (frequency < 2000) mid += power;
                else treble += power;
                flux += Math.Max(0, magnitude - _previous[i]);
                energy += power;
            }
            _previous[i] = magnitude;
        }
        // 对数频段复用本轮 FFT；按频率格与频段的重叠比例分配功率，低频窄带不会因没有格中心而全部留空
        double binWidth = _sampleRate / (double)WindowSize;
        for (int band = 0; band < _spectrum.Length; band++) {
            double lower = _spectrumEdges[band] / binWidth, upper = _spectrumEdges[band + 1] / binWidth;
            double power = 0;
            int first = Math.Max(1, (int)Math.Floor(lower + .5));
            int last = Math.Min(_powers.Length - 1, (int)Math.Ceiling(upper - .5));
            for (int bin = first; bin <= last; bin++) {
                double overlap = Math.Max(0, Math.Min(upper, bin + .5) - Math.Max(lower, bin - .5));
                power += _powers[bin] * overlap / _samples.Length;
            }
            _spectrum[band] = GetBandLevel(power);
        }
        double dt = _framesSinceAnalysis / (double)_sampleRate;
        _sinceOnset += dt;
        float onset = Current.Onset * (float)Math.Exp(-dt / .18);
        double excess = flux - _fluxAverage * 1.5 - .008;
        if (energy > .00001 && excess > 0 && _sinceOnset >= .12) {
            float candidate = (float)Math.Clamp(excess / Math.Max(.04, _fluxAverage * 3), 0, 1);
            if (candidate > .15f) { onset = candidate; unchecked { _sequence++; } _sinceOnset = 0; }
        }
        _fluxAverage += (flux - _fluxAverage) * (1 - Math.Exp(-dt / .5));
        Current = new(GetBandLevel(bass), GetBandLevel(mid), GetBandLevel(treble), onset, _sequence, true);
    }

    private float GetBandLevel(double power) {
        // 补上负频率镜像功率，按实际窗口的平均平方权重归一化，再开平方得到频段 RMS 估计
        double bandRms = Math.Sqrt(2 * power / _windowMeanSquare);
        return (float)Math.Clamp(bandRms * VisualGain, 0, 1);
    }

    private readonly int _sampleRate;
    private readonly double _windowMeanSquare;
    private readonly float[][] _samples;
    private readonly float[] _window = new float[WindowSize], _powers = new float[WindowSize / 2], _previous = new float[WindowSize / 2];
    private readonly Complex[] _fft = new Complex[WindowSize];
    private readonly float[] _spectrum = new float[AudioFeatures.SpectrumBandCount];
    private readonly double[] _spectrumEdges = new double[AudioFeatures.SpectrumBandCount + 1];
    private int _channel, _position, _filled, _framesSinceAnalysis;
    private uint _sequence;
    private double _fluxAverage;
    private double _sinceOnset = double.PositiveInfinity;
}
