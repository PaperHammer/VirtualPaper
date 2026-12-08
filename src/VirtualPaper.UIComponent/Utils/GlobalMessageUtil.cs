using System;
using System.Linq;
using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.ThreadContext;
using VirtualPaper.Models.Mvvm;
using VirtualPaper.UIComponent.Templates;
using VirtualPaper.UIComponent.Dialogs;
using VirtualPaper.UIComponent.Others;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils;

namespace VirtualPaper.UIComponent.Utils {
    /// <summary>
    /// 全局消息服务
    /// </summary>
    public static class GlobalMessageUtil {
        /// <summary>
        /// 同一次异步操作按消息级别汇总；嵌套调用共享结果，结束后恢复正常提示。
        /// 带业务操作按钮、自动关闭及显式替换的状态消息仍立即显示。
        /// </summary>
        public static IDisposable BeginBatch() => GlobalMessageBatch.Begin(PublishBatch);

        private static void PublishBatch(System.Collections.Generic.IReadOnlyList<GlobalMessageBatch.Entry> entries) {
            foreach (var (window, messages) in GlobalMessageBatch.Group(entries)) {
                if (messages.Length == 1) {
                    AddMsg(window, messages[0]);
                    continue;
                }
                var details = messages.Select(message => message.TechnicalDetails == null
                    ? message.Message : message.Message + "\n\n" + message.TechnicalDetails).ToArray();
                AddMsg(window, new GlobalMsgInfo(null, false,
                    string.Format(LanguageUtil.GetI18n("Messages_BatchSummary"), details.Length), null,
                    messages[0].Severity, LanguageUtil.GetI18n("Text_Details"), () => ShowMessageDetails(window, details)));
            }
        }

        private static async void ShowMessageDetails(ArcWindow? window, System.Collections.Generic.IReadOnlyList<string> details) {
            try {
                var owner = window ?? ArcWindowManager.MainWindow;
                var dialog = new ArcContentDialog {
                    Title = LanguageUtil.GetI18n("Text_Details"),
                    Content = new MessageSummaryView(details),
                    PrimaryButtonText = LanguageUtil.GetI18n("Text_Close"),
                    DefaultButton = ContentDialogButton.Primary,
                    DialogWidth = 720,
                    DialogHeight = 560,
                    VerticalContentAlignment = VerticalAlignment.Stretch,
                    XamlRoot = owner.Content.XamlRoot,
                    RequestedTheme = owner.ContentHost.AppRoot.RequestedTheme
                };
                // 列表自己滚动，关闭外层滚动以提供有限高度，保留行虚拟化
                ScrollViewer.SetVerticalScrollMode(dialog, ScrollMode.Disabled);
                ScrollViewer.SetVerticalScrollBarVisibility(dialog, ScrollBarVisibility.Disabled);
                await dialog.ShowAsync();
            }
            catch (Exception ex) {
                ArcLog.GetLogger<MessageSummaryView>().Error(ex);
                ShowError(GetExceptionMessage(ex), arcWindow: window);
            }
        }

        private static void AddMsg(
            ArcWindow? arcWindow,
            GlobalMsgInfo globalMsgInfo,
            bool isAllowDuplication = false,
            bool replaceExisting = false,
            bool aggregate = true) {
            if (!Constants.IsTestMode)
                arcWindow ??= ArcWindowManager.GetArcWindow(new(ArcWindowKey.Main));
            // Error details can be grouped; other action messages retain immediate delivery.
            if (aggregate && !isAllowDuplication && !replaceExisting
                && (globalMsgInfo.ActionCommand == null || globalMsgInfo.TechnicalDetails != null)
                && GlobalMessageBatch.TryAdd(new(arcWindow, globalMsgInfo))) return;

            if (Constants.IsTestMode || arcWindow == null) return;
            ExecuteOnUIThread(() => {
                // 固定 key 默认用于抑制重复消息；需要展示最新状态时，先移除同 key
                // 的旧消息，再添加新实例，使消息文本和操作回调一起更新。
                if (globalMsgInfo.Key != null && !isAllowDuplication) {
                    GlobalMsgInfo? existing = GetGlobalMsg(globalMsgInfo.Key, arcWindow);
                    if (existing != null) {
                        if (!replaceExisting) return;
                        arcWindow.InfobarMessages.Remove(existing);
                    }
                }

                // 如果key为null，生成唯一key（时间戳+随机数）
                if (globalMsgInfo.Key == null) {
                    globalMsgInfo.SetUniqueKey(GenerateUniqueKey());
                }

                globalMsgInfo.PropertyChanged += (sender, args) => {
                    if (args.PropertyName == nameof(GlobalMsgInfo.IsOpen)) {
                        if (sender is GlobalMsgInfo msg && !msg.IsOpen) {
                            RemoveMsg(msg, arcWindow);
                        }
                    }
                };

                if (!Constants.IsTestMode) {
                    arcWindow.InfobarMessages.Add(globalMsgInfo);
                }
            });
        }

        public static void CloseAndRemoveMsg(ArcWindow arcWindow, string key) {
            GlobalMessageBatch.Remove(arcWindow, key);
            if (Constants.IsTestMode) return;

            ExecuteOnUIThread(() => {
                if (key == null) return;

                var msg = GetGlobalMsg(key, arcWindow);
                if (msg != null) {
                    msg.IsOpen = false;
                }
            });
        }

        /// <summary>
        /// 显示信息消息
        /// </summary>
        public static void ShowInfo(string message, ArcWindow? arcWindow = null, string? key = null, bool isNeedLocalizer = false, string? extraMsg = null) {
            AddMsg(arcWindow, new GlobalMsgInfo(key, isNeedLocalizer, message, extraMsg, InfoBarSeverity.Informational));
        }

        /// <summary>
        /// 显示成功消息
        /// </summary>
        public static void ShowSuccess(
            string message,
            ArcWindow? arcWindow = null,
            string? key = null,
            bool isNeedLocalizer = false,
            string? extraMsg = null) {
            AddMsg(arcWindow, new GlobalMsgInfo(
                key,
                isNeedLocalizer,
                message,
                extraMsg,
                InfoBarSeverity.Success));
        }

        /// <summary>
        /// 显示包含可点击操作的成功消息。
        /// </summary>
        public static void ShowSuccess(
            string message,
            string actionText,
            Action action,
            ArcWindow? arcWindow = null,
            string? key = null,
            bool isNeedLocalizer = false,
            string? extraMsg = null) {
            AddMsg(arcWindow, new GlobalMsgInfo(
                key,
                isNeedLocalizer,
                message,
                extraMsg,
                InfoBarSeverity.Success,
                actionText,
                action));
        }

        /// <summary>
        /// 显示包含可点击操作的成功消息，并使用 key 替换已有消息。
        /// </summary>
        public static void ShowSuccess(
            string message,
            string actionText,
            Action action,
            bool replaceExisting,
            ArcWindow? arcWindow = null,
            string? key = null,
            bool isNeedLocalizer = false,
            string? extraMsg = null) {
            AddMsg(
                arcWindow,
                new GlobalMsgInfo(
                    key,
                    isNeedLocalizer,
                    message,
                    extraMsg,
                    InfoBarSeverity.Success,
                    actionText,
                    action),
                replaceExisting: replaceExisting);
        }

        /// <summary>
        /// 显示警告消息
        /// </summary>
        public static void ShowWarning(string message, ArcWindow? arcWindow = null, string? key = null, bool isNeedLocalizer = false, string? extraMsg = null) {
            AddMsg(arcWindow, new GlobalMsgInfo(key, isNeedLocalizer, message, extraMsg, InfoBarSeverity.Warning));
        }

        /// <summary>
        /// 显示错误消息
        /// </summary>
        public static void ShowError(string message, ArcWindow? arcWindow = null, string? key = null, bool isNeedLocalizer = false, string? extraMsg = null) {
            AddMsg(arcWindow, new GlobalMsgInfo(key, isNeedLocalizer, message, extraMsg, InfoBarSeverity.Error));
        }

        /// <summary>显示用户提示，并将独立保存的技术信息放入详情。</summary>
        public static void ShowErrorWithDetails(string message, string? technicalDetails, ArcWindow? arcWindow = null,
            string? key = null, bool isNeedLocalizer = false, string? extraMsg = null) {
            if (string.IsNullOrWhiteSpace(technicalDetails)) {
                ShowError(message, arcWindow, key, isNeedLocalizer, extraMsg);
                return;
            }
            ShowDetailedError(isNeedLocalizer ? LanguageUtil.GetI18n(message) : message, technicalDetails, arcWindow, key, extraMsg);
        }

        /// <summary>
        /// 显示异常信息
        /// </summary>
        public static void ShowException(Exception ex, ArcWindow? arcWindow = null, string? key = null, bool isNeedLocalizer = false, string? extraMsg = null) {
            string resourceKey = UserErrorMessage.GetResourceKey(ex);
            string message = isNeedLocalizer ? LanguageUtil.GetI18n(ex.Message) : LanguageUtil.GetI18n(resourceKey);
            if (resourceKey == "UserError_Canceled") {
                AddMsg(arcWindow, new GlobalMsgInfo(key, false, message, extraMsg, InfoBarSeverity.Informational));
                return;
            }

            // Keep a text snapshot rather than retaining the exception and its object graph.
            ShowDetailedError(message, ex.ToString(), arcWindow, key, extraMsg);
        }

        private static void ShowDetailedError(string message, string details, ArcWindow? arcWindow, string? key, string? extraMsg) {
            AddMsg(arcWindow, new GlobalMsgInfo(key, false, message, extraMsg, InfoBarSeverity.Error,
                LanguageUtil.GetI18n("Text_Details"), () => ShowMessageDetails(arcWindow, [message + extraMsg, details])) {
                TechnicalDetails = details
            });
        }

        public static string GetExceptionMessage(Exception exception) =>
            LanguageUtil.GetI18n(UserErrorMessage.GetResourceKey(exception));

        public static void ShowCanceled(ArcWindow? arcWindow = null) {
            AddMsg(arcWindow, new GlobalMsgInfo(
                key: Constants.I18n.InfobarMsg_Cancel,
                isNeedLocalizer: true,
                msgOri18nKey: Constants.I18n.InfobarMsg_Cancel,
                extraMsg: null,
                infoBarSeverity: InfoBarSeverity.Informational));
        }

        /// <summary>
        /// 清除所有消息
        /// </summary>
        public static void ClearAll(ArcWindow? arcWindow = null) {
            if (Constants.IsTestMode) return;

            arcWindow ??= ArcWindowManager.GetArcWindow(new(ArcWindowKey.Main))!;
            ExecuteOnUIThread(() => {
                foreach (var msg in arcWindow.InfobarMessages.ToList()) {
                    msg.IsOpen = false;
                }
                arcWindow.InfobarMessages.Clear();
            });
        }

        /// <summary>
        /// 检查是否存在指定key的消息
        /// </summary>
        public static bool ContainsKey(ArcWindow arcWindow, string key) {
            if (key == null || Constants.IsTestMode) return false;
            return GetGlobalMsg(key, arcWindow) != null;
        }

        /// <summary>
        /// 显示自动关闭的消息
        /// </summary>
        public static void ShowAutoCloseMessage(string message, InfoBarSeverity severity, int autoCloseDelay = 5000, string? key = null, ArcWindow? arcWindow = null) {
            if (Constants.IsTestMode) return;

            var msgInfo = new GlobalMsgInfo(key, false, message, null, severity);
            AddMsg(arcWindow, msgInfo, aggregate: false);

            System.Threading.Tasks.Task.Delay(autoCloseDelay).ContinueWith(t => {
                if (msgInfo.Key != null) {
                    CloseAndRemoveMsg(arcWindow ?? ArcWindowManager.GetArcWindow(new(ArcWindowKey.Main))!, msgInfo.Key);
                }
            }, System.Threading.Tasks.TaskScheduler.Default);
        }

        /// <summary>
        /// 更新现有消息内容
        /// </summary>
        public static void UpdateMessage(string key, string newMessage, bool isNeedLocalizer = false, ArcWindow? arcWindow = null) {
            if (key == null || Constants.IsTestMode) return;

            ExecuteOnUIThread(() => {
                var msg = GetGlobalMsg(key, arcWindow);
                if (msg != null) {
                    msg.Message = isNeedLocalizer ? LanguageUtil.GetI18n(newMessage) : newMessage;
                }
            });
        }

        /// <summary>
        /// 批量添加消息
        /// </summary>
        public static void AddMessages(ArcWindow? arcWindow = null, params (string message, InfoBarSeverity severity, string key)[] messages) {
            if (Constants.IsTestMode) return;

            foreach (var (message, severity, key) in messages) {
                AddMsg(arcWindow, new GlobalMsgInfo(key, false, message, null, severity));
            }
        }

        /// <summary>
        /// 获取指定key的消息（key为null时返回null）
        /// </summary>
        private static GlobalMsgInfo? GetGlobalMsg(string key, ArcWindow? arcWindow = null) {
            if (key == null || Constants.IsTestMode) return null;
            arcWindow ??= ArcWindowManager.GetArcWindow(new(ArcWindowKey.Main))!;
            return arcWindow.InfobarMessages.FirstOrDefault(m => m.Key == key);
        }

        /// <summary>
        /// 移除消息
        /// </summary>
        private static void RemoveMsg(GlobalMsgInfo msg, ArcWindow? arcWindow = null) {
            if (Constants.IsTestMode) return;

            arcWindow ??= ArcWindowManager.GetArcWindow(new(ArcWindowKey.Main))!;
            ExecuteOnUIThread(() => {
                arcWindow.InfobarMessages.Remove(msg);
            });
        }

        /// <summary>
        /// 生成唯一key（时间戳+随机数）
        /// </summary>
        private static string GenerateUniqueKey() {
            return $"msg_{DateTime.Now:yyyyMMddHHmmssfff}_{Guid.NewGuid():N}";
        }

        private static void ExecuteOnUIThread(Action action, bool synchronous = false) {
            CrossThreadInvoker.InvokeOnUIThread(action, synchronous);
        }
    }

    /// <summary>
    /// 全局消息信息
    /// </summary>
    public partial class GlobalMsgInfo : ObservableObject {
        private bool _isOpen = false;
        private string? _key;

        public bool IsOpen {
            get => _isOpen;
            set { _isOpen = value; OnPropertyChanged(); }
        }

        /// <summary>
        /// 消息键（为null时表示可以重复展示）
        /// </summary>
        public string? Key => _key;

        public string Message { get; set; }
        public string? TechnicalDetails { get; internal set; }
        public InfoBarSeverity Severity { get; set; }
        public string? ActionText { get; }
        public ICommand? ActionCommand { get; }
        public Visibility ActionVisibility => ActionCommand == null
            ? Visibility.Collapsed
            : Visibility.Visible;

        public GlobalMsgInfo(
            string? key,
            bool isNeedLocalizer,
            string msgOri18nKey,
            string? extraMsg,
            InfoBarSeverity infoBarSeverity)
            : this(
                key,
                isNeedLocalizer,
                msgOri18nKey,
                extraMsg,
                infoBarSeverity,
                null,
                null) { }

        public GlobalMsgInfo(
            string? key,
            bool isNeedLocalizer,
            string msgOri18nKey,
            string? extraMsg,
            InfoBarSeverity infoBarSeverity,
            string? actionText,
            Action? action = null) {
            _key = key;
            Severity = infoBarSeverity;

            var mainMessage = isNeedLocalizer ? LanguageUtil.GetI18n(msgOri18nKey) : msgOri18nKey;
            Message = extraMsg != null ? mainMessage + extraMsg : mainMessage;
            ActionText = actionText;
            ActionCommand = action == null || string.IsNullOrWhiteSpace(actionText)
                ? null
                : new RelayCommand(action);

            IsOpen = true;
        }

        /// <summary>
        /// 设置唯一key（用于key为null时生成唯一标识）
        /// </summary>
        internal void SetUniqueKey(string uniqueKey) {
            _key = uniqueKey;
        }
    }
}
