using System.Buffers.Binary;
using NAudio.Wave;

namespace VirtualPaper.Cores.SystemAudio;

/// <summary>一次缓冲分析得到的归一化音量，各声道合并统计，不保留原始采样数据</summary>
/// <param name="Peak">最大绝对振幅，范围为 0～1，反映瞬时峰值</param>
/// <param name="Rms">均方根音量，范围为 0～1，反映整段采样的整体强度</param>
internal readonly record struct AudioLevels(float Peak, float Rms);

/// <summary>按设备采样格式解析音频缓冲，计算峰值和均方根音量</summary>
internal static class AudioLevelAnalyzer {
    /// <summary>同步分析完整采样，忽略末尾不足一个采样的数据；空缓冲返回零音量</summary>
    /// <param name="buffer">按声道交错排列的原始采样字节</param>
    /// <param name="format">设备格式，支持 PCM 8/16/24/32 位和 IEEE 浮点 32/64 位采样</param>
    /// <exception cref="NotSupportedException">设备的采样格式不受支持</exception>
    public static AudioLevels Read(ReadOnlySpan<byte> buffer, WaveFormat format, AudioSpectrumAnalyzer? spectrum = null) {
        int bits = format.BitsPerSample;
        // 普通格式直接看 Encoding，扩展格式则看 SubFormat，区分浮点采样和整数 PCM
        bool floating = format.Encoding == WaveFormatEncoding.IeeeFloat
            || format is WaveFormatExtensible extended && extended.SubFormat == FloatSubtype;
        bool pcm = format.Encoding == WaveFormatEncoding.Pcm
            || format is WaveFormatExtensible ext && ext.SubFormat == PcmSubtype;
        // 先验证编码与位宽的组合，避免将未知格式按整数 PCM 解码
        if (!(floating && bits is 32 or 64) && !(pcm && bits is 8 or 16 or 24 or 32))
            throw new NotSupportedException("The output device has an unsupported audio sample format.");
        // stride 是一个声道单个采样的字节数，count 是所有声道的完整采样总数，不是音频帧数
        int stride = bits / 8, count = buffer.Length / stride;
        double squares = 0, peak = 0;
        // 只遍历完整采样，忽略末尾不完整的字节；Slice 仅建立视图，不复制缓冲
        for (int offset = 0; offset + stride <= buffer.Length; offset += stride) {
            var sample = buffer.Slice(offset, stride);
            // 以小端字节序解码：浮点数直接读取振幅，整数 PCM 除以 2^(位宽-1) 归一化
            double value = floating ? bits == 32 ? BinaryPrimitives.ReadSingleLittleEndian(sample) : BinaryPrimitives.ReadDoubleLittleEndian(sample)
                : bits switch {
                    // 8 位 PCM 使用无符号数，128 表示静音，需先减去零点偏移
                    8 => (sample[0] - 128) / 128d,
                    16 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768d,
                    // 三个字节拼成 24 位整数，左移再算术右移，将最高位的符号扩展到 32 位
                    24 => ((sample[0] | sample[1] << 8 | sample[2] << 16) << 8 >> 8) / 8388608d,
                    _ => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648d
                };
            // 非有限值按静音处理，超范围的浮点采样截断，避免结果出现 NaN 或越界
            value = double.IsFinite(value) ? Math.Clamp(value, -1, 1) : 0;
            spectrum?.AddSample((float)value);
            // 波形有正负方向，平方和与最大绝对值都将正负振幅计入音量
            squares += value * value;
            peak = Math.Max(peak, Math.Abs(value));
        }
        // RMS = √(振幅平方和 / 采样数)，表示整段采样的整体强度；空缓冲返回零，避免除零
        return new((float)peak, count == 0 ? 0 : (float)Math.Sqrt(squares / count));
    }

    // WAVE_FORMAT_EXTENSIBLE 通过子格式区分 IEEE 浮点与整数 PCM
    private static readonly Guid FloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid PcmSubtype = new("00000001-0000-0010-8000-00aa00389b71");
}
