using System.Threading.Tasks;
using VirtualPaper.IntelligentPanel.Models;

namespace VirtualPaper.IntelligentPanel.Services {
    public readonly record struct TaskCloseDecision(bool Close, bool DontRemind);

    public interface IIntelligentTaskDialogs {
        Task<TaskCloseDecision> ConfirmCloseAsync(int activeCount, int temporaryCount, bool allowDontRemind);
        Task<bool> ConfirmRemoveAsync();
        /// <summary>显示原始素材与结果对比，返回 true 表示用户选择预览完整的视频结果</summary>
        Task<bool> ShowComparisonAsync(SuperResolutionTaskItem task);
    }
}
