using System;
using System.IO;
using System.Text.Json;
using Microsoft.UI.Xaml;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Utils.Storage;
using VirtualPaper.Models.Cores;
using VirtualPaper.PlayerWeb.Core.Interfaces;
using VirtualPaper.PlayerWeb.Core.ViewModels;
using VirtualPaper.PlayerWeb.Core.WebView.Pages;
using VirtualPaper.UIComponent.Templates;
using VirtualPaper.UIComponent.Utils;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace VirtualPaper.PlayerWeb.Core.WebView.Windows {
    /// <summary>
    /// An empty window that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class PreviewWithWeb : ArcWindow, IApplyService {
        public event EventHandler<ApplyEventArgs>? Applied;

        public override ArcWindowHost ContentHost => this.MainHost;
        public override ArcWindowManagerKey Key => _windowKey;

        public PreviewWithWeb(string jsonString, string? previewUrl = null, GeneralInfoViewModel? information = null) {
            Information = information ?? new GeneralInfoViewModel(null);
            _ownsInformation = information == null;
            _startArgs = JsonSerializer.Deserialize<StartArgsWeb>(jsonString);
            _windowKey = new ArcWindowManagerKey(ArcWindowKey.PlayerWebCore, _startArgs.FilePath + _startArgs.RuntimeType);
            _previewUrl = previewUrl;
            this.InitializeComponent();
            Closed += (_, _) => _closed = true;
            InitializeWindow();

            AfterFeReady();
        }

        private async void NaviContent_Loaded(object sender, RoutedEventArgs e) {
            if (_closed) return;
            try {
                var payload = new FrameworkPayload() {
                    [NaviPayloadKey.StartArgs.ToString()] = _startArgs,
                    [NaviPayloadKey.IWpBasicData.ToString()] = _wpBasicData,
                    [GeneralInfoViewModel.PayloadKey] = Information,
                    [NaviPayloadKey.ArcWindow.ToString()] = this,
                    [NaviPayloadKey.ApplyService.ToString()] = this,
                    [PageWithPlaying.PreviewUrlPayloadKey] = _previewUrl,
                };
                NaviContent.Navigate(typeof(PageWithPlaying), payload);
            }
            catch (Exception ex) {
                ArcLog.GetLogger<PageWithPlaying>().Error(ex);
            }
        }
        
        private async void AfterFeReady() {
            _wpBasicData ??= await WpBasicData.LoadAsync(_startArgs.WpBasicDataFilePath);
            if (_closed) return;
            if (_ownsInformation) Information.UpdateData(_wpBasicData);
            string windowTitle = !string.IsNullOrEmpty(_wpBasicData.Title) ? $"{_wpBasicData.Title} (Preview)" :
                (!string.IsNullOrEmpty(_startArgs.FilePath) ? $"{Path.GetFileName(_startArgs.FilePath)} (Preview)" : "Virtual Paper PlayerWeb (Preview)");
            this.Title = this.MainHost.Title = windowTitle;
        }

        public void OnApply(ApplyEventArgs args) {
            Applied?.Invoke(this, args);
        }

        private readonly StartArgsWeb? _startArgs;
        public GeneralInfoViewModel Information { get; }
        private readonly bool _ownsInformation;
        private readonly ArcWindowManagerKey _windowKey;
        private readonly string? _previewUrl;
        private WpBasicData _wpBasicData;
        private bool _closed;
    }
}
