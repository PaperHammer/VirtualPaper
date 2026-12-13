using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using VirtualPaper.Common;
using VirtualPaper.Common.Events;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Utils.Storage;
using VirtualPaper.PlayerWeb.Core.Interfaces;
using VirtualPaper.PlayerWeb.Core.Utils.Interfaces;
using VirtualPaper.UIComponent.Utils;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace VirtualPaper.PlayerWeb.Core.WebView.Components.General {
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class GeneralEffect : Page, IDisposable {
        public GeneralEffect() {
            this.InitializeComponent();
            Loaded += PresetPage_Loaded;
            Unloaded += PresetPage_Unloaded;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e) {
            base.OnNavigatedTo(e);
            if (e.Parameter is FrameworkPayload payload) {
                payload.TryGet(NaviPayloadKey.IEffectService.ToString(), out _effectService);
                payload.TryGet(NaviPayloadKey.StartArgs.ToString(), out _startArgs);
                payload.TryGet(NaviPayloadKey.ApplyService.ToString(), out _applyService);
                AttachPresetOwner(payload);
            }
        }

        private void MainGrid_Loaded(object sender, RoutedEventArgs e) {
            if (_isInitialized) return;

            _isInitialized = true;
            InitUI();
        }

        private void InitUI() {
            PreCleanup();
            string? path = _startArgs?.WpEffectFilePathUsing;
            if (_effectService == null || string.IsNullOrWhiteSpace(path)) {
                return;
            }

            SetParameters(JsonNodeUtil.GetWritableJson(path).AsObject(), false);
        }

        private void PreCleanup() {
            SetDepthOfFieldGuide(false);
            _atmosphereButton?.Flyout?.Hide();
            _atmospherePanel.Children.Clear();
            _spectrumButton?.Flyout?.Hide();
            _spectrumPanel.Children.Clear();
            _parallaxButton?.Flyout?.Hide();
            _parallaxPanel.Children.Clear();
            _depthOfFieldButton?.Flyout?.Hide();
            _depthOfFieldPanel.Children.Clear();
            skPanel.Children.Clear();
        }

        private void EnsureEffectProperties(JsonObject properties) {
            AtmosphereProperties.EnsureAtmosphereProperties(properties);
            if (CurrentRuntimeType == RuntimeType.RImage3D) {
                ParallaxProperties.EnsureDepthProperties(properties);
            }
        }

        #region generate ui
        private void GenerateUIElements() {
            if (_wpEffectData == null) return;

            UIElement? obj = null;
            foreach (var item in _wpEffectData.AsObject().OrderBy(item => SpectrumPropertyOrder(item.Key))) {
                if (item.Value == null) {
                    ArcLog.GetLogger<GeneralEffect>().Warn($"Skipping empty effect property '{item.Key}'.");
                    continue;
                }
                var property = item.Value.AsObject();
                if (GetRequiredProperty(property, "Type") is not { } typeNode
                    || GetRequiredProperty(property, "Value") is not { } valueNode) continue;
                string uiElementType = typeNode.ToString();
                if (uiElementType.Equals("Slider", StringComparison.OrdinalIgnoreCase)) {
                    Slider slider;
                    if (_controls.TryGetValue(item.Key, out var value) && value is Slider cachedSlider) {
                        slider = cachedSlider;
                        slider.Value = JsonNodeUtil.GetDouble(valueNode);
                    }
                    else {
                        if (GetRequiredProperty(property, "Max") is not { } maxNode
                            || GetRequiredProperty(property, "Min") is not { } minNode) continue;
                        slider = new Slider() {
                            Name = item.Key,
                            MinWidth = MIN_WIDTH,
                            Margin = MARGIN,
                            Maximum = JsonNodeUtil.GetDouble(maxNode),
                            Minimum = JsonNodeUtil.GetDouble(minNode),
                            Value = JsonNodeUtil.GetDouble(valueNode),
                        };
                        var stepJsonNode = property["Step"];
                        if (stepJsonNode != null) {
                            slider.StepFrequency = JsonNodeUtil.GetDouble(stepJsonNode);
                        }
                        slider.ValueChanged += Slider_ValueChanged;
                        if (IsFocusGuideSlider(slider)) {
                            slider.AddHandler(PointerPressedEvent, new PointerEventHandler(DepthSlider_PointerPressed), true);
                            slider.AddHandler(PointerReleasedEvent, new PointerEventHandler(DepthSlider_PointerEnded), true);
                            slider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(DepthSlider_PointerEnded), true);
                            slider.AddHandler(PointerCanceledEvent, new PointerEventHandler(DepthSlider_PointerCanceled), true);
                        }
                    }
                    obj = slider;
                }
                else if (uiElementType.Equals("Textbox", StringComparison.OrdinalIgnoreCase)) {
                    TextBox tb;
                    if (_controls.TryGetValue(item.Key, out var value) && value is TextBox cachedTextBox) {
                        tb = cachedTextBox;
                        tb.Text = valueNode.ToString();
                    }
                    else {
                        tb = new TextBox {
                            Name = item.Key,
                            Text = valueNode.ToString(),
                            AcceptsReturn = true,
                            MaxWidth = MIN_WIDTH,
                            MinWidth = MIN_WIDTH,
                            HorizontalAlignment = HorizontalAlignment.Left,
                            Margin = MARGIN
                        };
                        tb.TextChanged += Textbox_TextChanged;
                    }
                    obj = tb;
                }
                else if (uiElementType.Equals("CheckBox", StringComparison.OrdinalIgnoreCase)) {
                    if (GetRequiredProperty(property, "Text") is not { } textNode) continue;
                    CheckBox chk;
                    if (_controls.TryGetValue(item.Key, out var value) && value is CheckBox cachedCheckBox) {
                        chk = cachedCheckBox;
                        chk.IsChecked = (bool)valueNode;
                        chk.Content = LanguageUtil.GetI18n(string.Concat(Constants.I18n.EffectPrefix_, textNode.ToString()));
                    }
                    else {
                        chk = new CheckBox {
                            Name = item.Key,
                            Content = LanguageUtil.GetI18n(string.Concat(Constants.I18n.EffectPrefix_, textNode.ToString())),
                            IsChecked = (bool)valueNode,
                            HorizontalAlignment = HorizontalAlignment.Left,
                            MinWidth = MIN_WIDTH,
                            Margin = MARGIN
                        };
                        var helpJsonNode = property["Help"];
                        if (helpJsonNode != null) {
                            ToolTipService.SetToolTip(
                                chk,
                                new ToolTip() { Content = LanguageUtil.GetI18n(helpJsonNode.ToString()), Visibility = Visibility.Visible });
                        }
                        chk.Checked += Checkbox_CheckedChanged;
                        chk.Unchecked += Checkbox_CheckedChanged;
                    }
                    obj = chk;
                }
                else if (uiElementType.Equals("Dropdown", StringComparison.OrdinalIgnoreCase)) {
                    ComboBox cmbBox;
                    if (_controls.TryGetValue(item.Key, out var value) && value is ComboBox cachedComboBox) {
                        cmbBox = cachedComboBox;
                        cmbBox.SelectedIndex = (int)valueNode;
                    }
                    else {
                        if (GetRequiredProperty(property, "Items") is not { } itemsNode) continue;
                        cmbBox = new ComboBox() {
                            Name = item.Key,
                            MinWidth = MIN_WIDTH,
                            HorizontalAlignment = HorizontalAlignment.Left,
                            Margin = MARGIN,
                        };
                        var array = itemsNode.AsArray();
                        foreach (var dropItem in array) {
                            if (dropItem == null) {
                                ArcLog.GetLogger<GeneralEffect>().Warn($"Dropdown '{item.Key}' contains an empty item.");
                                cmbBox.Items.Add(string.Empty);
                                continue;
                            }
                            string text = dropItem.ToString();
                            cmbBox.Items.Add(GetDropdownItemText(item.Key, text));
                        }
                        // Selecting before Items exist can coerce a saved choice to -1.
                        cmbBox.SelectedIndex = (int)valueNode;
                        cmbBox.SelectionChanged += ComboBox_SelectionChanged;
                    }
                    obj = cmbBox;
                }
                else if (uiElementType.Equals("Label", StringComparison.OrdinalIgnoreCase)) {
                    TextBlock label;
                    if (_controls.TryGetValue(item.Key, out var value) && value is TextBlock cachedLabel) {
                        label = cachedLabel;
                        label.Text = valueNode.ToString();
                    }
                    else {
                        label = new TextBlock {
                            Name = item.Key,
                            Text = valueNode.ToString(),
                            MinWidth = MIN_WIDTH,
                            HorizontalAlignment = HorizontalAlignment.Left,
                            Margin = MARGIN
                        };
                        var helpJsonNode = property["Help"];
                        if (helpJsonNode != null) {
                            ToolTipService.SetToolTip(
                                label,
                                new ToolTip() { Content = LanguageUtil.GetI18n(helpJsonNode.ToString()), Visibility = Visibility.Visible });
                        }
                    }
                    obj = label;
                }
                else {
                    continue;
                }

                // Title for Slider, ComboBox..
                var textJsonNode = property["Text"];
                if (textJsonNode != null &&
                    !uiElementType.Equals("Checkbox", StringComparison.OrdinalIgnoreCase) &&
                    !uiElementType.Equals("Label", StringComparison.OrdinalIgnoreCase)) {

                    var title = LanguageUtil.GetI18n(string.Concat(Constants.I18n.EffectPrefix_, textJsonNode.ToString()));
                    TextBlock tb;
                    if (uiElementType.Equals("Slider", StringComparison.OrdinalIgnoreCase)) {
                        tb = SetSliderExtra(item.Key, JsonNodeUtil.GetDouble(valueNode), title);
                    }
                    else {
                        tb = new TextBlock {
                            Text = title,
                            HorizontalAlignment = HorizontalAlignment.Left,
                            MinWidth = MIN_WIDTH,
                        };
                        AddUIElement(item.Key + "_Title", tb, false);
                    }

                    var helpJsonNode = property["Help"];
                    if (helpJsonNode != null) {
                        ToolTipService.SetToolTip(
                            tb,
                            new ToolTip { Content = LanguageUtil.GetI18n(helpJsonNode.ToString()), Visibility = Visibility.Visible });
                    }
                }

                AddUIElement(item.Key, obj, true);
            }
            RefreshAtmosphereStyleOptions();
            RefreshSpectrumOptions();
            UpdateAtmosphereSummary();
            UpdateSpectrumSummary();
            UpdateParallaxSummary();
            UpdateDepthOfFieldSummary();
        }

        private static string GetDropdownItemText(string propertyName, string item) => propertyName switch {
            nameof(UniverseCostumise.Atmosphere) => LanguageUtil.GetI18n("Atmosphere_" + item),
            nameof(UniverseCostumise.AtmosphereStyle) => LanguageUtil.GetI18n("AtmosphereStyle_" + item),
            nameof(UniverseCostumise.SpectrumStyle) => LanguageUtil.GetI18n("AtmosphereStyle_" + item),
            nameof(UniverseCostumise.SpectrumPosition) => LanguageUtil.GetI18n("SpectrumPosition_" + item),
            nameof(UniverseCostumise.SpectrumColor) => LanguageUtil.GetI18n("SpectrumColor_" + item),
            nameof(Picture3DCostumize.ParallaxStrength) => LanguageUtil.GetI18n("ParallaxStrength_" + item),
            _ => item,
        };

        private void RefreshAtmosphereStyleOptions() {
            if (_wpEffectData == null || !_controls.TryGetValue(nameof(UniverseCostumise.AtmosphereStyle), out var control)
                || control is not ComboBox styles) return;
            styles.SelectionChanged -= ComboBox_SelectionChanged;
            var property = _wpEffectData[nameof(UniverseCostumise.AtmosphereStyle)]!;
            styles.Items.Clear();
            foreach (var item in property["Items"]!.AsArray()) {
                styles.Items.Add(GetDropdownItemText(nameof(UniverseCostumise.AtmosphereStyle), item!.ToString()));
            }
            bool hasStyles = styles.Items.Count > 0;
            styles.IsEnabled = hasStyles;
            styles.SelectedIndex = hasStyles ? (int)property["Value"]! : -1;
            styles.SelectionChanged += ComboBox_SelectionChanged;
            if (_controls.TryGetValue(nameof(UniverseCostumise.AtmosphereIntensity), out var intensity)
                && intensity is Slider slider) {
                slider.IsEnabled = hasStyles;
            }
            if (_controls.TryGetValue(nameof(UniverseCostumise.AtmosphereMusicReactive), out var music)
                && music is CheckBox checkbox) checkbox.IsEnabled = hasStyles;
        }

        private static int SpectrumPropertyOrder(string name) => name switch {
            nameof(UniverseCostumise.SpectrumEnabled) => 1,
            nameof(UniverseCostumise.SpectrumStyle) => 2,
            nameof(UniverseCostumise.SpectrumIntensity) => 3,
            nameof(UniverseCostumise.SpectrumPosition) => 4,
            nameof(UniverseCostumise.SpectrumSize) => 5,
            nameof(UniverseCostumise.SpectrumColor) => 6,
            nameof(UniverseCostumise.SpectrumSensitivity) => 7,
            _ => 0
        };

        private void RefreshSpectrumOptions() {
            bool enabled = _wpEffectData?[nameof(UniverseCostumise.SpectrumEnabled)]?["Value"]?.GetValue<bool>() == true;
            foreach (var (name, element) in _controls) {
                if (AtmosphereProperties.IsSpectrumProperty(name) && name != nameof(UniverseCostumise.SpectrumEnabled)
                    && element is Control control) control.IsEnabled = enabled;
            }
        }

        private void UpdateSpectrumSummary() {
            if (_spectrumSummary == null || _wpEffectData == null) return;
            string text = LanguageUtil.GetI18n("Atmosphere_None");
            if (_controls.TryGetValue(nameof(UniverseCostumise.SpectrumEnabled), out var toggle) && toggle is CheckBox { IsChecked: true }
                && _controls.TryGetValue(nameof(UniverseCostumise.SpectrumStyle), out var style) && style is ComboBox selected) {
                double intensity = JsonNodeUtil.GetDouble(_wpEffectData[nameof(UniverseCostumise.SpectrumIntensity)]!["Value"]!);
                text = $"{selected.SelectedItem} · {intensity:0.#}%";
            }
            _spectrumSummary.Text = text;
        }

        private TextBlock SetSliderExtra(string name, double value, string title) {
            var valueText = new TextBlock {
                Name = name + "_Value",
                HorizontalAlignment = HorizontalAlignment.Right,
                Text = value.ToString("0.#"),
                FontWeight = Microsoft.UI.Text.FontWeights.Bold
            };
            _controls[name + "_Value"] = valueText;

            var grid = new Grid {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinWidth = MIN_WIDTH
            };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var tb = new TextBlock {
                Text = title,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(tb, 0);
            Grid.SetColumn(valueText, 1);

            grid.Children.Add(tb);
            grid.Children.Add(valueText);

            AddUIElement(name + "_Title", grid, false);

            return tb;
        }

        private void AddUIElement(string name, UIElement obj, bool needTrack) {
            if (needTrack) AutomationProperties.SetAutomationId(obj, "GeneralEffect." + name);
            var propertyName = name.EndsWith("_Title", StringComparison.Ordinal) ? name[..^6] : name;
            if (AtmosphereProperties.IsSpectrumProperty(propertyName)) {
                if (_spectrumPanel.Children.Count == 0)
                    AddEffectFlyout("SpectrumOptions", "Atmosphere_Spectrum", _spectrumPanel, ref _spectrumButton, ref _spectrumSummary);
                if (obj is FrameworkElement element) element.HorizontalAlignment = HorizontalAlignment.Stretch;
                _spectrumPanel.Children.Add(WrapPresetParameter(obj, needTrack));
                if (propertyName == nameof(UniverseCostumise.SpectrumEnabled) && needTrack)
                    _spectrumPanel.Children.Add(new TextBlock {
                        Text = LanguageUtil.GetI18n(Constants.I18n.Effect_Help_SpectrumEnabled),
                        FontSize = 12, Opacity = .75, TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 0, 8)
                    });
            }
            else if (propertyName is nameof(UniverseCostumise.Atmosphere)
                or nameof(UniverseCostumise.AtmosphereStyle)
                or nameof(UniverseCostumise.AtmosphereIntensity)
                or nameof(UniverseCostumise.AtmosphereMusicReactive)) {
                if (_atmospherePanel.Children.Count == 0) {
                    AddEffectFlyout("AtmosphereOptions", "EffectPrefix_Atmosphere", _atmospherePanel,
                        ref _atmosphereButton, ref _atmosphereSummary);
                }
                if (obj is FrameworkElement element) element.HorizontalAlignment = HorizontalAlignment.Stretch;
                _atmospherePanel.Children.Add(WrapPresetParameter(obj, needTrack));
            }
            else if (CurrentRuntimeType == RuntimeType.RImage3D
                && propertyName is nameof(Picture3DCostumize.Parallax)
                    or nameof(Picture3DCostumize.ParallaxStrength)
                    or nameof(Picture3DCostumize.ParallaxAutoDrift)) {
                if (_parallaxPanel.Children.Count == 0) {
                    AddEffectFlyout("ParallaxOptions", "EffectPrefix_Parallax3D", _parallaxPanel,
                        ref _parallaxButton, ref _parallaxSummary);
                }
                if (obj is FrameworkElement element) element.HorizontalAlignment = HorizontalAlignment.Stretch;
                if (name == nameof(Picture3DCostumize.Parallax) && obj is CheckBox mouse) {
                    mouse.Content = LanguageUtil.GetI18n("ParallaxMode_Mouse");
                }
                _parallaxPanel.Children.Add(WrapPresetParameter(obj, needTrack));
            }
            else if (CurrentRuntimeType == RuntimeType.RImage3D
                && propertyName is nameof(Picture3DCostumize.DepthOfField)
                    or nameof(Picture3DCostumize.DepthOfFieldStrength)
                    or nameof(Picture3DCostumize.DepthOfFieldFocus)
                    or nameof(Picture3DCostumize.DepthOfFieldRange)) {
                if (_depthOfFieldPanel.Children.Count == 0) {
                    AddEffectFlyout("DepthOfFieldOptions", "EffectPrefix_DepthOfField", _depthOfFieldPanel,
                        ref _depthOfFieldButton, ref _depthOfFieldSummary);
                }
                if (obj is FrameworkElement element) element.HorizontalAlignment = HorizontalAlignment.Stretch;
                _depthOfFieldPanel.Children.Add(WrapPresetParameter(obj, needTrack));
            }
            else {
                skPanel.Children.Add(WrapPresetParameter(obj, needTrack));
            }
            if (needTrack) {
                _controls[name] = obj;
            }
        }

        private void AddEffectFlyout(string name, string titleKey, StackPanel panel,
            ref DropDownButton? button, ref TextBlock? summary) {
            if (button == null) {
                summary = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
                button = new DropDownButton {
                    Name = name,
                    Content = summary,
                    Width = MIN_WIDTH,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Margin = MARGIN,
                    Flyout = new Flyout {
                        Content = name is "AtmosphereOptions" or "SpectrumOptions" ? new ScrollViewer {
                            Content = panel, MaxHeight = 520, Padding = new Thickness(0, 0, 12, 0),
                            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                        } : panel,
                        Placement = FlyoutPlacementMode.Bottom
                    }
                };
                AutomationProperties.SetAutomationId(button, "GeneralEffect." + name);
                if (name == "DepthOfFieldOptions") button.Flyout.Closed += DepthOfFieldFlyout_Closed;
            }
            UpdatePresetSummaryLayout(button, summary);
            skPanel.Children.Add(new TextBlock { Text = LanguageUtil.GetI18n(titleKey) });
            skPanel.Children.Add(button);
        }

        private void UpdateParallaxSummary() {
            if (_parallaxSummary == null || _parallaxButton == null) return;
            var modes = new List<string>();
            if (_controls.TryGetValue(nameof(Picture3DCostumize.Parallax), out var mouse)
                && mouse is CheckBox { IsChecked: true }) {
                modes.Add(LanguageUtil.GetI18n("ParallaxMode_Mouse"));
            }
            if (_controls.TryGetValue(nameof(Picture3DCostumize.ParallaxAutoDrift), out var auto)
                && auto is CheckBox { IsChecked: true }) {
                modes.Add(LanguageUtil.GetI18n("ParallaxMode_Auto"));
            }
            var text = LanguageUtil.GetI18n("Text_Off");
            if (_controls.TryGetValue(nameof(Picture3DCostumize.ParallaxStrength), out var control)
                && control is ComboBox strengths) {
                strengths.IsEnabled = modes.Count > 0;
                if (modes.Count > 0) text = $"{strengths.SelectedItem} · {string.Join(" · ", modes)}";
            }
            _parallaxSummary.Text = text;
            AutomationProperties.SetName(_parallaxButton, $"{LanguageUtil.GetI18n("EffectPrefix_Parallax3D")}: {text}");
            ToolTipService.SetToolTip(_parallaxButton, text);
        }

        private void UpdateDepthOfFieldSummary() {
            if (_depthOfFieldSummary == null || _depthOfFieldButton == null) return;
            bool enabled = _controls.TryGetValue(nameof(Picture3DCostumize.DepthOfField), out var control)
                && control is CheckBox { IsChecked: true };
            foreach (string name in new[] { nameof(Picture3DCostumize.DepthOfFieldStrength),
                nameof(Picture3DCostumize.DepthOfFieldFocus), nameof(Picture3DCostumize.DepthOfFieldRange) }) {
                if (_controls.TryGetValue(name, out var parameter)) ((Control)parameter).IsEnabled = enabled;
            }
            var text = LanguageUtil.GetI18n(enabled ? "Text_On" : "Text_Off");
            if (enabled && _controls.TryGetValue(nameof(Picture3DCostumize.DepthOfFieldStrength), out var strength)
                && strength is Slider slider) text += $" · {slider.Value:0}%";
            _depthOfFieldSummary.Text = text;
            AutomationProperties.SetName(_depthOfFieldButton, $"{LanguageUtil.GetI18n("EffectPrefix_DepthOfField")}: {text}");
            ToolTipService.SetToolTip(_depthOfFieldButton, text);
        }

        private void UpdateAtmosphereSummary() {
            if (_atmosphereSummary == null || _atmosphereButton == null || _wpEffectData == null) return;
            var text = LanguageUtil.GetI18n("Atmosphere_None");
            if (_controls.TryGetValue(nameof(UniverseCostumise.Atmosphere), out var effectControl)
                && effectControl is ComboBox { SelectedIndex: > 0 } effects
                && _controls.TryGetValue(nameof(UniverseCostumise.AtmosphereStyle), out var styleControl)
                && styleControl is ComboBox { SelectedIndex: >= 0 } styles) {
                var intensity = JsonNodeUtil.GetDouble(_wpEffectData[nameof(UniverseCostumise.AtmosphereIntensity)]!["Value"]!);
                text = $"{effects.SelectedItem} · {styles.SelectedItem} · {intensity:0.#}%";
            }
            _atmosphereSummary.Text = text;
            AutomationProperties.SetName(_atmosphereButton, $"{LanguageUtil.GetI18n("EffectPrefix_Atmosphere")}: {text}");
            ToolTipService.SetToolTip(_atmosphereButton, text);
        }

        private void UnSubscribe() {
            SetDepthOfFieldGuide(false);
            foreach (var kvp in _controls) {
                var control = kvp.Value;
                if (control is Slider slider) {
                    slider.ValueChanged -= Slider_ValueChanged;
                    if (IsFocusGuideSlider(slider)) {
                        slider.RemoveHandler(PointerPressedEvent, new PointerEventHandler(DepthSlider_PointerPressed));
                        slider.RemoveHandler(PointerReleasedEvent, new PointerEventHandler(DepthSlider_PointerEnded));
                        slider.RemoveHandler(PointerCaptureLostEvent, new PointerEventHandler(DepthSlider_PointerEnded));
                        slider.RemoveHandler(PointerCanceledEvent, new PointerEventHandler(DepthSlider_PointerCanceled));
                    }
                }
                else if (control is TextBox tb) {
                    tb.TextChanged -= Textbox_TextChanged;
                }
                else if (control is CheckBox chk) {
                    chk.Checked -= Checkbox_CheckedChanged;
                    chk.Unchecked -= Checkbox_CheckedChanged;
                }
                else if (control is ComboBox cmbBox) {
                    cmbBox.SelectionChanged -= ComboBox_SelectionChanged;
                }
            }
            _controls.Clear();
            _presetParameterHosts.Clear();
        }
        #endregion

        #region ui event
        // Rebuilt controls can still have queued notifications. Only the current
        // control may change the model; repeated values are ignored by each handler.
        private bool CanUpdateParameter(Control control) => !_rebuildingParameters && !_isDisposed
            && _controls.TryGetValue(control.Name, out var current) && ReferenceEquals(current, control);

        private static bool IsFocusGuideSlider(Slider slider) => slider.Name is
            nameof(Picture3DCostumize.DepthOfFieldFocus)
            or nameof(Picture3DCostumize.DepthOfFieldRange);

        private uint? _depthOfFieldPointerId;
        private void DepthSlider_PointerPressed(object sender, PointerRoutedEventArgs e) {
            if (_depthOfFieldPointerId.HasValue || sender is not Slider slider || !CanUpdateParameter(slider)) return;
            _depthOfFieldPointerId = e.Pointer.PointerId;
            SetDepthOfFieldGuideDragging(true);
        }

        private void DepthSlider_PointerEnded(object sender, PointerRoutedEventArgs e) {
            if (_depthOfFieldPointerId != e.Pointer.PointerId) return;
            _depthOfFieldPointerId = null;
            SetDepthOfFieldGuideDragging(false);
        }

        private void DepthSlider_PointerCanceled(object sender, PointerRoutedEventArgs e) {
            if (_depthOfFieldPointerId == e.Pointer.PointerId) SetDepthOfFieldGuide(false);
        }
        private void DepthOfFieldFlyout_Closed(object? sender, object e) => SetDepthOfFieldGuide(false);

        private void SetDepthOfFieldGuideDragging(bool dragging) =>
            _effectService?.UpdateEffectValue(new EffectValueChanged<bool> {
                ControlName = "Checkbox", PropertyName = ParallaxProperties.DepthOfFieldGuideDragging, Value = dragging
            });

        private bool _depthOfFieldGuideVisible;
        private void SetDepthOfFieldGuide(bool visible) {
            bool wasDragging = _depthOfFieldPointerId.HasValue;
            if (!visible) _depthOfFieldPointerId = null;
            if (!visible && !_depthOfFieldGuideVisible && !wasDragging) return;
            _depthOfFieldGuideVisible = visible;
            _effectService?.UpdateEffectValue(new EffectValueChanged<bool> {
                ControlName = "Checkbox", PropertyName = ParallaxProperties.DepthOfFieldGuide, Value = visible
            });
        }

        #region slider
        private void Slider_ValueChanged(object sender, RangeBaseValueChangedEventArgs? e = null) {
            try {
                var item = (Slider)sender;
                if (!CanUpdateParameter(item) || _wpEffectData?[item.Name] is not JsonObject property
                    || GetRequiredProperty(property, "Value") is not { } valueNode
                    || JsonNodeUtil.GetDouble(valueNode) == item.Value) return;
                property["Value"] = item.Value;

                string valueKey = item.Name + "_Value";
                if (_controls.TryGetValue(valueKey, out var control) && control is TextBlock valueText) {
                    valueText.Text = item.Value.ToString("0.#");
                }

                OnEffectValueChanged(new EffectValueChanged<double> { ControlName = "Slider", PropertyName = item.Name, Value = (double)item.Value });
                if (IsFocusGuideSlider(item)) SetDepthOfFieldGuide(true);
                else if (item.Name == nameof(Picture3DCostumize.DepthOfFieldStrength)) SetDepthOfFieldGuide(false);
            }
            catch { }
        }
        #endregion

        #region dropdown
        private void ComboBox_SelectionChanged(object sender, SelectionChangedEventArgs? e = null) {
            try {
                var item = (ComboBox)sender;
                if (!CanUpdateParameter(item) || item.SelectedIndex < 0
                    || _wpEffectData?[item.Name] is not JsonObject property
                    || GetRequiredProperty(property, "Value") is not { } valueNode
                    || (int)valueNode == item.SelectedIndex) return;
                property["Value"] = item.SelectedIndex;
                if (item.Name == nameof(UniverseCostumise.Atmosphere)) {
                    AtmosphereProperties.UpdateStyleItems(_wpEffectData.AsObject());
                    RefreshAtmosphereStyleOptions();
                    if (item.SelectedIndex != 0) {
                        OnEffectValueChanged(new EffectValueChanged<int> {
                            ControlName = "Dropdown",
                            PropertyName = nameof(UniverseCostumise.AtmosphereStyle),
                            Value = (int)_wpEffectData[nameof(UniverseCostumise.AtmosphereStyle)]!["Value"]!
                        });
                    }
                }
                OnEffectValueChanged(new EffectValueChanged<int> { ControlName = "Dropdown", PropertyName = item.Name, Value = item.SelectedIndex });
            }
            catch { }
        }

        //private void FolderCmbBox_SelectionChanged(object sender, SelectionChangedEventArgs ex)
        //{
        //    try
        //    {
        //        var menuItem = (ComboBox)sender;
        //        var propertyName = (menuItem.Parent as StackPanel).Name;
        //        var filePath = Path.Combine(_wpEffectData[propertyName]["Folder"].ToString(), menuItem.SelectedItem.ToString()); //filename is unique.
        //        WallpaperSendMsg(new VirtualPaperFolderDropdown() { Name = propertyName, Value = filePath });
        //        _wpEffectData[propertyName]["Value"] = menuItem.SelectedItem.ToString();
        //        //UpdatePropertyFile();
        //    }
        //    catch { }
        //}

        //private async void FolderDropDownOpenFileBtn_Click(object sender, RoutedEventArgs ex)
        //{
        //    try
        //    {
        //        var btn = sender as Button;
        //        //find folder selection ComboBox
        //        var panel = btn.Parent as StackPanel;
        //        var cmbBox = panel.Children[0] as ComboBox;

        //        foreach (var lp in _wpEffectData)
        //        {
        //            string uiElementType = lp.Value["Type"].ToString();
        //            if (uiElementType.Equals("folderDropdown", StringComparison.OrdinalIgnoreCase) && panel.Name == lp.Key)
        //            {
        //                var filePicker = new FileOpenPicker();
        //                var filterString = lp.Value["Filter"].ToString();
        //                var filter = filterString == "*" ? new string[] { "*" } : filterString.Replace("*", string.Empty).Split("|");
        //                foreach (var item in filter)
        //                {
        //                    filePicker.FileTypeFilter.Block(item);
        //                }
        //                var selectedFiles = await filePicker.PickMultipleFilesAsync();
        //                if (selectedFiles.Count > 0)
        //                {
        //                    var destFiles = new List<string>();
        //                    var destFolder = Path.Combine(Path.GetDirectoryName(_runtimeData.FilePath), lp.Value["folder"].ToString());
        //                    //copy the new file over..
        //                    foreach (var srcFile in selectedFiles)
        //                    {
        //                        var destFile = Path.Combine(destFolder, Path.GetFileName(srcFile.Path));
        //                        if (!File.Exists(destFile))
        //                        {
        //                            File.Copy(srcFile.Path, destFile);
        //                        }
        //                        else
        //                        {
        //                            destFile = FileUtil.NextAvailableFilename(destFile);
        //                            File.Copy(srcFile.Path, destFile);
        //                        }
        //                        destFiles.Block(Path.GetFileName(destFile));
        //                    }
        //                    destFiles.Sort();
        //                    //add copied files to bottom of dropdown..
        //                    foreach (var file in destFiles)
        //                    {
        //                        cmbBox.Items.Block(file);
        //                    }

        //                    if (selectedFiles.Count == 1)
        //                    {
        //                        cmbBox.SelectedIndex = cmbBox.Items.Count - 1;
        //                    }
        //                }
        //                break;
        //            }
        //        }
        //    }
        //    catch (Exception ex)
        //    {
        //        App.Log.Error(ex);
        //    }
        //}

        //private static string[] GetFileNames(string path, string searchPattern, SearchOption searchOption)
        //{
        //    string[] searchPatterns = searchPattern.Split('|');
        //    List<string> files = [];
        //    foreach (string sp in searchPatterns)
        //        files.AddRange(System.IO.Directory.GetFiles(path, sp, searchOption));
        //    files.Sort();

        //    List<string> tmp = [];
        //    foreach (var item in files)
        //    {
        //        tmp.Block(Path.GetFileName(item));
        //    }
        //    return tmp.ToArray();
        //}
        #endregion

        #region color picker
        //private void ColorPicker_ColorChanged(Microsoft.UI.Xaml.Controls.ColorPicker sender, ColorChangedEventArgs args)
        //{
        //    try
        //    {
        //        var panel = sender.Tag as StackPanel;
        //        var colorPickerBtn = panel.Children[0] as ColorPickerButton;
        //        colorPickerBtn.SelectedColor = Color.FromArgb(
        //            255,
        //            args.NewColor.R,
        //            args.NewColor.G,
        //            args.NewColor.B
        //        );

        //        WallpaperSendMsg(new VirtualPaperColorPicker() { Name = panel.Name, Value = ToHexValue(args.NewColor) });
        //        _wpEffectData[panel.Name]["Value"] = ToHexValue(args.NewColor);
        //        //UpdatePropertyFile();
        //    }
        //    catch (Exception ex)
        //    {
        //        App.Log.Error(ex);
        //    }
        //}

        //public static Color GetColorAt(int x, int y)
        //{
        //    IntPtr desk = Native.GetDesktopWindow();
        //    IntPtr dc = Native.GetWindowDC(desk);
        //    try
        //    {
        //        int a = (int)Native.GetPixel(dc, x, y);
        //        return Color.FromArgb(255, (byte)((a >> 0) & 0xff), (byte)((a >> 8) & 0xff), (byte)((a >> 16) & 0xff));
        //    }
        //    finally
        //    {
        //        Native.ReleaseDC(desk, dc);
        //    }
        //}

        //private static string ToHexValue(Color color)
        //{
        //    return "#" + color.R.ToString("X2") +
        //                 color.G.ToString("X2") +
        //                 color.B.ToString("X2");
        //}

        //public SolidColorBrush GetSolidColorBrush(string hexaColor)
        //{
        //    return new SolidColorBrush(Color.FromArgb(
        //            255,
        //            Convert.ToByte(hexaColor.Substring(1, 2), 16),
        //            Convert.ToByte(hexaColor.Substring(3, 2), 16),
        //            Convert.ToByte(hexaColor.Substring(5, 2), 16)
        //        ));
        //}
        #endregion

        #region button
        private void RestoretBtn_Click(object sender, RoutedEventArgs e) {
            string? sourcePath = _startArgs?.WpEffectFilePathUsing;
            string? temporaryPath = _startArgs?.WpEffectFilePathTemporary;
            if (_effectService == null || string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(temporaryPath)) {
                return;
            }

            btnRestore.IsEnabled = false;

            File.Copy(sourcePath, temporaryPath, true);
            InitUI();
            SendAllEffectValues();
            EndPresetTrial();

            btnRestore.IsEnabled = true;
        }

        private void SaveAndApplyBtn_Click(object sender, RoutedEventArgs e) {
            UpdatePropertyFile(true);
            EndPresetTrial();
            _applyService?.OnApply(new ApplyEventArgs() {
                WpEffectFilePathUsing = _startArgs.WpEffectFilePathUsing,
                WpEffectFilePathTemplate = _startArgs.WpEffectFilePathTemplate,
                WpEffectFilePathTemporary = _startArgs.WpEffectFilePathTemporary,
            });
        }
        #endregion

        #region checkbox
        private void Checkbox_CheckedChanged(object sender, RoutedEventArgs? e = null) {
            try {
                var item = (CheckBox)sender;
                bool isChecked = item.IsChecked == true;
                if (!CanUpdateParameter(item) || _wpEffectData?[item.Name] is not JsonObject property
                    || GetRequiredProperty(property, "Value") is not { } valueNode
                    || (bool)valueNode == isChecked) return;
                property["Value"] = isChecked;
                OnEffectValueChanged(new EffectValueChanged<bool> { ControlName = "Checkbox", PropertyName = item.Name, Value = isChecked });
            }
            catch { }
        }
        #endregion

        #region textbox
        private void Textbox_TextChanged(object sender, TextChangedEventArgs? e = null) {
            try {
                var item = (TextBox)sender;
                if (!CanUpdateParameter(item) || _wpEffectData?[item.Name] is not JsonObject property
                    || GetRequiredProperty(property, "Value") is not { } valueNode
                    || valueNode.ToString() == item.Text) return;
                property["Value"] = item.Text;
                OnEffectValueChanged(new EffectValueChanged<string> { ControlName = "Textbox", PropertyName = item.Name, Value = item.Text });
            }
            catch { }
        }
        #endregion
        #endregion

        #region value changed        
        private void OnEffectValueChanged<T>(EffectValueChanged<T> e) {
            if (_rebuildingParameters) return;
            ShowCustomPresetSelection();
            _effectService?.UpdateEffectValue(e);
            ParametersChanged?.Invoke(this, EventArgs.Empty);
            if (e.PropertyName == nameof(UniverseCostumise.SpectrumEnabled)) RefreshSpectrumOptions();
            if (AtmosphereProperties.IsSpectrumProperty(e.PropertyName)) UpdateSpectrumSummary();
            if (e.PropertyName is nameof(UniverseCostumise.Atmosphere)
                or nameof(UniverseCostumise.AtmosphereStyle)
                or nameof(UniverseCostumise.AtmosphereIntensity)) {
                UpdateAtmosphereSummary();
            }
            if (e.PropertyName is nameof(Picture3DCostumize.Parallax)
                or nameof(Picture3DCostumize.ParallaxStrength)
                or nameof(Picture3DCostumize.ParallaxAutoDrift)) {
                UpdateParallaxSummary();
            }
            if (e.PropertyName is nameof(Picture3DCostumize.DepthOfField)
                or nameof(Picture3DCostumize.DepthOfFieldStrength)
                or nameof(Picture3DCostumize.DepthOfFieldFocus)
                or nameof(Picture3DCostumize.DepthOfFieldRange)) {
                UpdateDepthOfFieldSummary();
                if (e.PropertyName == nameof(Picture3DCostumize.DepthOfField) && e.Value is false)
                    SetDepthOfFieldGuide(false);
            }
        }
        #endregion

        #region utils
        private static JsonNode? GetRequiredProperty(JsonObject property, string name) {
            if (property[name] is { } value) return value;
            ArcLog.GetLogger<GeneralEffect>().Warn($"Required effect property '{name}' is missing.");
            return null;
        }

        private void UpdatePropertyFile(bool isSave) {
            string? path = _startArgs?.WpEffectFilePathUsing;
            if (isSave && !string.IsNullOrWhiteSpace(path) && _wpEffectData != null) {
                JsonNodeUtil.Write(path, _wpEffectData);
            }
        }
        #endregion

        #region dispose
        private bool _isDisposed;
        private void Dispose(bool disposing) {
            if (!_isDisposed) {
                if (disposing) {
                    DetachPresetEvents();
                    _atmosphereButton?.Flyout?.Hide();
                    _spectrumButton?.Flyout?.Hide();
                    _parallaxButton?.Flyout?.Hide();
                    _depthOfFieldButton?.Flyout?.Hide();
                    UnSubscribe();
                }
                _controls.Clear();
                _isDisposed = true;
            }
        }

        public void Dispose() {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        #endregion

        private Thickness MARGIN = new Thickness(0, 4, 0, 12);
        private const double MIN_WIDTH = 200;
        private readonly StackPanel _atmospherePanel = new() { MinWidth = 260, MaxWidth = 320 };
        private readonly StackPanel _spectrumPanel = new() { MinWidth = 260, MaxWidth = 320 };
        private DropDownButton? _spectrumButton;
        private TextBlock? _spectrumSummary;
        private DropDownButton? _atmosphereButton;
        private TextBlock? _atmosphereSummary;
        private readonly StackPanel _parallaxPanel = new() { MinWidth = 260, MaxWidth = 320 };
        private DropDownButton? _parallaxButton;
        private TextBlock? _parallaxSummary;
        private readonly StackPanel _depthOfFieldPanel = new() { MinWidth = 260, MaxWidth = 320 };
        private DropDownButton? _depthOfFieldButton;
        private TextBlock? _depthOfFieldSummary;
        private JsonNode? _wpEffectData;
        private StartArgsWeb _startArgs = null!;
        private IEffectService _effectService = null!;
        private readonly Dictionary<string, UIElement> _controls = [];
        private bool _isInitialized;
        private IApplyService? _applyService;
    }
}
