using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualPaper.WpSettingsPanel.Utils.Interfaces;

public interface ILockScreenService {
    // 仅返回有明确原始文件来源的图片；无法确认时抛出异常，不回退到默认图或最近使用
    // 调用方负责释放预览流，不能把当前图片当作系统背景模式的备份
    Task<Stream> OpenCurrentImageAsync(CancellationToken token = default);
    Task SetImageAsync(string path, CancellationToken token = default);
    Task<bool> OpenWindowsSettingsAsync();
}
