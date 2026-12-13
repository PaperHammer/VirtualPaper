using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VirtualPaper.Common;
using VirtualPaper.Common.Events;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Utils.Storage;
using VirtualPaper.PlayerWeb.Core.Interfaces;
using VirtualPaper.PlayerWeb.Core.Utils.Interfaces;
using VirtualPaper.PlayerWeb.Core.WebView.Components.General;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class GeneralEffectTests {
    public static async Task EditRestoreSaveAndReopenAsync(UiTestContext context, RuntimeType runtime) {
        context.RecordStep($"GeneralEffect {runtime}: prepare parameters");
        var properties = EffectPresets.Defaults(runtime);
        if (runtime == RuntimeType.RImage) {
            properties.Remove(nameof(Picture3DCostumize.Parallax));
        }
        AtmosphereProperties.EnsureAtmosphereProperties(properties);
        properties["Atmosphere"]!["Value"] = (int)AtmosphereEffect.Snow;
        properties["AtmosphereIntensity"]!["Value"] = 50;
        var args = new StartArgsWeb {
            RuntimeType = runtime.ToString(),
            WpEffectFilePathUsing = Path.Combine(context.Root, "using.json"),
            WpEffectFilePathTemplate = Path.Combine(context.Root, "template.json"),
            WpEffectFilePathTemporary = Path.Combine(context.Root, "temporary.json")
        };
        foreach (var path in new[] { args.WpEffectFilePathUsing, args.WpEffectFilePathTemplate, args.WpEffectFilePathTemporary })
            JsonNodeUtil.Write(path, properties);
        var effects = new RecordingEffects();
        var apply = new RecordingApply();
        var payload = new FrameworkPayload {
            [NaviPayloadKey.StartArgs] = args,
            [NaviPayloadKey.IEffectService] = effects,
            [NaviPayloadKey.ApplyService] = apply
        };
        var page = await context.OpenAsync<GeneralEffect>(payload);
        var panel = (StackPanel)page.FindName("skPanel");
        var groups = panel.Children.OfType<DropDownButton>().ToArray();
        Check(groups.Length == (runtime == RuntimeType.RImage3D ? 4 : 2), "Unexpected effect groups");
        var groupCounts = groups.Select(GroupCount).ToArray();
        int rootCount = panel.Children.Count;
        var atmosphere = groups.Single(group => group.Name == "AtmosphereOptions");

        for (int i = 0; i < 5; i++) {
            context.RecordStep($"GeneralEffect {runtime}: restore iteration {i + 1}");
            var slider = await OpenIntensityAsync(context, atmosphere);
            Pattern<IRangeValueProvider>(slider, PatternInterface.RangeValue).SetValue(75);
            await context.WaitAsync(() => effects.Intensity == 75);
            atmosphere.Flyout.Hide();
            await context.WaitAsync(() => !slider.IsLoaded);
            Invoke((Button)page.FindName("btnRestore"));
            // Restore rebuilds parameter controls; inspect the current control,
            // not the slider detached from the preceding flyout.
            await context.WaitAsync(() => GroupPanel(atmosphere).Children
                .OfType<Slider>().Single(control => control.Name == "AtmosphereIntensity").Value == 50);
            Check(panel.Children.Count == rootCount, "Root controls accumulated after restore");
            Check(groups.Select(GroupCount).SequenceEqual(groupCounts), "Flyout controls accumulated after restore");
            Check(groups.All(group => panel.Children.Contains(group)), "A flyout detached after restore");
        }

        context.RecordStep($"GeneralEffect {runtime}: preset trial");
        await VerifyPresetTrialAsync(context, page, effects, args);
        context.RecordStep($"GeneralEffect {runtime}: atmosphere choices");
        await VerifyNewAtmosphereChoicesAsync(context, atmosphere, effects);
        context.RecordStep($"GeneralEffect {runtime}: spectrum");
        await VerifySpectrumAsync(context, page, groups.Single(group => group.Name == "SpectrumOptions"));
        if (runtime == RuntimeType.RImage3D) {
            context.RecordStep("GeneralEffect RImage3D: depth controls");
            await VerifyDepthOfFieldAsync(context, groups.Single(group => group.Name == "DepthOfFieldOptions"), effects);
        }

        context.RecordStep($"GeneralEffect {runtime}: save and reopen");
        var edited = await OpenIntensityAsync(context, atmosphere);
        Pattern<IRangeValueProvider>(edited, PatternInterface.RangeValue).SetValue(71);
        await context.WaitAsync(() => effects.Intensity == 71);
        atmosphere.Flyout.Hide();
        await context.WaitAsync(() => !edited.IsLoaded);
        Invoke((Button)page.FindName("btnSaveAndApply"));
        await context.WaitAsync(() => apply.Args != null);
        Check(apply.Args!.WpEffectFilePathUsing == args.WpEffectFilePathUsing, "Apply used a different config path");
        Check(JsonNodeUtil.GetWritableJson(args.WpEffectFilePathUsing)["AtmosphereIntensity"]!["Value"]!.GetValue<double>() == 71,
            "Apply did not persist the edited intensity");

        // Recreate the production page and verify the visible control reads the saved config.
        var reopened = await context.OpenAsync<GeneralEffect>(payload);
        var reopenedPanel = (StackPanel)reopened.FindName("skPanel");
        Check(reopenedPanel.Children.Count == rootCount, "Reopened page has a different control count");
        var reopenedGroup = reopenedPanel.Children.OfType<DropDownButton>().Single(group => group.Name == "AtmosphereOptions");
        var restored = await OpenIntensityAsync(context, reopenedGroup);
        Check(restored.Value == 71, "Reopened UI did not load the saved intensity");
        Check(reopened.GetPresetParameters()["Atmosphere"]!["Value"]!.GetValue<int>() == (int)AtmosphereEffect.LightShafts
            && reopened.GetPresetParameters()["AtmosphereStyle"]!["Value"]!.GetValue<int>() == 1,
            "Reopened UI did not retain the new atmosphere effect and style");
        reopenedGroup.Flyout.Hide();
        await context.WaitAsync(() => !restored.IsLoaded);
        var spectrum = reopened.GetPresetParameters();
        Check(spectrum["SpectrumEnabled"]!["Value"]!.GetValue<bool>()
            && spectrum["SpectrumStyle"]!["Value"]!.GetValue<int>() == 7
            && spectrum["SpectrumIntensity"]!["Value"]!.GetValue<double>() == 63,
            "Reopened UI did not retain the independent spectrum options");
        if (runtime == RuntimeType.RImage3D) {
            var saved = reopened.GetPresetParameters();
            Check(saved["DepthOfField"]!["Value"]!.GetValue<bool>()
                && (double)saved["DepthOfFieldStrength"]!["Value"]! == 65
                && (double)saved["DepthOfFieldFocus"]!["Value"]! == 25
                && (double)saved["DepthOfFieldRange"]!["Value"]! == 10,
                "Reopened UI did not retain depth-of-field parameters");
        }
        context.RecordStep($"GeneralEffect {runtime}: localized layouts");
        await VerifyLocalizedOptionsAsync(context, payload, runtime);
    }

    private static async Task VerifyLocalizedOptionsAsync(UiTestContext context, FrameworkPayload payload, RuntimeType runtime) {
        var samples = new List<object>();
        try {
            foreach (string locale in new[] { "de-DE", "fr-FR", "ru-RU" }) {
                await LanguageUtil.SetLanguageAsync(locale);
                foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark }) {
                    var page = await context.OpenAsync<GeneralEffect>(payload);
                    page.RequestedTheme = theme;
                    await context.ResizeAsync(480, 780);
                    var groups = ((StackPanel)page.FindName("skPanel")).Children.OfType<DropDownButton>()
                        .Where(group => group.Name is "AtmosphereOptions" or "SpectrumOptions" or "DepthOfFieldOptions");
                    foreach (var group in groups) {
                        context.RecordStep($"GeneralEffect {runtime}: {locale} {theme} {group.Name}");
                        group.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                        await context.WaitForLayoutAsync();
                        Pattern<IExpandCollapseProvider>(group, PatternInterface.ExpandCollapse).Expand();
                        var panel = GroupPanel(group);
                        await context.WaitAsync(() => panel.IsLoaded && panel.ActualWidth > 0, "Localized effect flyout");
                        await context.WaitForLayoutAsync();
                        Check(panel.ActualWidth <= page.XamlRoot.Size.Width, "Localized effect options overflow the small window");
                        Check(TextBlocks(panel).All(text => !text.IsTextTrimmed), "Localized effect option text is trimmed");
                        group.Flyout.Hide();
                        await context.WaitAsync(() => !panel.IsLoaded);
                        samples.Add(new { Runtime = runtime.ToString(), Locale = locale, Theme = theme.ToString(), Width = 480, Group = group.Name });
                    }
                }
            }
        }
        finally { await LanguageUtil.SetLanguageAsync("en-US"); }
        context.Evidence["LocalizedEffectOptionLayouts"] = samples;

        static IEnumerable<TextBlock> TextBlocks(DependencyObject root) {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++) {
                var child = VisualTreeHelper.GetChild(root, index);
                if (child is TextBlock text) yield return text;
                foreach (var descendant in TextBlocks(child)) yield return descendant;
            }
        }
    }

    private static async Task VerifyDepthOfFieldAsync(UiTestContext context, DropDownButton group, RecordingEffects effects) {
        group.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        await context.WaitForLayoutAsync();
        Pattern<IExpandCollapseProvider>(group, PatternInterface.ExpandCollapse).Expand();
        var panel = GroupPanel(group);
        var enabled = panel.Children.OfType<CheckBox>().Single(control => control.Name == "DepthOfField");
        await context.WaitAsync(() => enabled.IsLoaded, "Open depth-of-field options");
        var sliders = panel.Children.OfType<Slider>().ToArray();
        Check(sliders.Length == 3 && sliders.All(slider => !slider.IsEnabled), "Depth blur should default to off");
        var range = sliders.Single(slider => slider.Name == "DepthOfFieldRange");
        Check(range.Minimum == 1 && range.Maximum == 30, "Focus width should use the bounded depth range");
        enabled.IsChecked = true;
        await context.WaitAsync(() => effects.DepthOfField == true && sliders.All(slider => slider.IsEnabled));
        var strength = sliders.Single(slider => slider.Name == "DepthOfFieldStrength");
        Pattern<IRangeValueProvider>(strength, PatternInterface.RangeValue).SetValue(65);
        Check(effects.FocusGuide != true, "Editing blur strength should not show the focus guide");
        var focus = sliders.Single(slider => slider.Name == "DepthOfFieldFocus");
        Pattern<IRangeValueProvider>(focus, PatternInterface.RangeValue).SetValue(25);
        Check(effects.FocusGuide == true, "Editing focus position did not show the focus guide");
        Pattern<IRangeValueProvider>(strength, PatternInterface.RangeValue).SetValue(66);
        Check(effects.FocusGuide == false, "Editing blur strength should clear an already visible focus guide");
        Pattern<IRangeValueProvider>(strength, PatternInterface.RangeValue).SetValue(65);
        Pattern<IRangeValueProvider>(range, PatternInterface.RangeValue).SetValue(12);
        Check(effects.FocusGuide == true, "Editing focus width did not show the focus guide");
        Pattern<IRangeValueProvider>(range, PatternInterface.RangeValue).SetValue(10);
        enabled.IsChecked = false;
        await context.WaitAsync(() => effects.DepthOfField == false && sliders.All(slider => !slider.IsEnabled));
        Check(effects.FocusGuide == false, "Disabling depth blur did not hide the focus guide");
        Check(sliders.Single(slider => slider.Name == "DepthOfFieldStrength").Value == 65, "Disabling blur lost its parameters");
        enabled.IsChecked = true;
        await context.WaitAsync(() => effects.DepthOfField == true);
        group.Flyout.Hide();
        await context.WaitAsync(() => !enabled.IsLoaded);
    }

    private static StackPanel GroupPanel(DropDownButton group) => ((Flyout)group.Flyout).Content switch {
        StackPanel panel => panel,
        ScrollViewer { Content: StackPanel panel } => panel,
        _ => throw new InvalidOperationException("Unexpected effect flyout content")
    };

    private static int GroupCount(DropDownButton group) => (GroupPanel(group)).Children.Count;

    private static async Task VerifySpectrumAsync(UiTestContext context, GeneralEffect page, DropDownButton group) {
        group.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        await context.WaitForLayoutAsync();
        Pattern<IExpandCollapseProvider>(group, PatternInterface.ExpandCollapse).Expand();
        var controls = GroupPanel(group).Children;
        var enabled = controls.OfType<CheckBox>().Single(control => control.Name == "SpectrumEnabled");
        await context.WaitAsync(() => enabled.IsLoaded, "Open independent spectrum options");
        var options = controls.OfType<Control>().Where(control => control != enabled).ToArray();
        Check(options.All(control => !control.IsEnabled), "Disabled spectrum left editable options");
        enabled.IsChecked = true;
        Check(options.All(control => control.IsEnabled), "Spectrum did not enable its own options");
        var style = controls.OfType<ComboBox>().Single(control => control.Name == "SpectrumStyle");
        Check(style.Items.Count == 8, "Spectrum must retain the five styles and add aurora, orbital core and terrain");
        foreach (int choice in new[] { 0, 4, 1, 3, 2, 5, 6, 7 }) {
            style.SelectedIndex = choice;
            await context.WaitAsync(() => page.GetPresetParameters()["SpectrumStyle"]!["Value"]!.GetValue<int>() == choice);
        }
        Pattern<IRangeValueProvider>(controls.OfType<Slider>().Single(control => control.Name == "SpectrumIntensity"), PatternInterface.RangeValue).SetValue(63);
        enabled.IsChecked = false;
        Check(page.GetPresetParameters()["Atmosphere"]!["Value"]!.GetValue<int>() == (int)AtmosphereEffect.LightShafts,
            "Disabling spectrum changed the independently selected atmosphere");
        enabled.IsChecked = true;
        Check(style.SelectedIndex == 7, "Toggling spectrum lost its style");
        group.Flyout.Hide();
        await context.WaitAsync(() => !enabled.IsLoaded);
        context.Evidence["IndependentSpectrumToggleStyleIntensityAndPersistenceVerified"] = true;
    }

    private static async Task VerifyNewAtmosphereChoicesAsync(UiTestContext context, DropDownButton group, RecordingEffects effects) {
        var intensity = await OpenIntensityAsync(context, group);
        var controls = (GroupPanel(group)).Children;
        var selector = controls.OfType<ComboBox>().Single(item => item.Name == "Atmosphere");
        var styles = controls.OfType<ComboBox>().Single(item => item.Name == "AtmosphereStyle");
        Check(selector.Items.Count == 10, "Atmosphere list must retain the original choices and append both new effects");
        foreach (var (effect, name, secondStyle) in new[] {
            (AtmosphereEffect.Fog, "Atmosphere_Fog", "AtmosphereStyle_CoolMist"),
            (AtmosphereEffect.LightShafts, "Atmosphere_LightShafts", "AtmosphereStyle_Moonlight"),
        }) {
            Check(selector.Items[(int)effect]?.ToString() == LanguageUtil.GetI18n(name), "New effect label is not localized");
            selector.SelectedIndex = (int)effect;
            await context.WaitAsync(() => effects.Atmosphere == (int)effect && styles.Items.Count == 2);
            Check(styles.Items[1]?.ToString() == LanguageUtil.GetI18n(secondStyle), "New effect styles did not follow the selected effect");
            styles.SelectedIndex = 0;
            styles.SelectedIndex = 1;
            await context.WaitAsync(() => effects.AtmosphereStyle == 1);
        }
        group.Flyout.Hide();
        await context.WaitAsync(() => !intensity.IsLoaded);
        context.Evidence["FogAndLightShaftChoicesVerified"] = true;
    }

    private static async Task VerifyPresetTrialAsync(UiTestContext context, GeneralEffect page, RecordingEffects effects, StartArgsWeb args) {
        var selector = (ComboBox)page.FindName("PresetSelector");
        await context.WaitAsync(() => selector.Items.OfType<ComboBoxItem>().Any(item => Equals(item.Tag, "builtin:Snow")),
            "Load effect preset choices");
        string before = page.GetPresetParameters().ToJsonString();
        string effectPath = args.WpEffectFilePathUsing
            ?? throw new InvalidOperationException("The preset trial is missing its effect configuration path.");
        string saved = await File.ReadAllTextAsync(effectPath);
        int edits = 0;
        EventHandler onEdited = (_, _) => edits++;
        page.ParametersChanged += onEdited;
        try {
            foreach (string id in new[] { "builtin:Soft", "builtin:Snow" }) {
                var presetItem = selector.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, id));
                var preset = (EffectPreset)presetItem.DataContext;
                selector.SelectedItem = presetItem;
                await context.WaitForLayoutAsync();
                Check(ReferenceEquals(selector.SelectedItem, presetItem), "Loading parameter controls reset the selected preset to Custom");
                Check(edits == 0, "Loading a preset emitted a manual parameter edit");
                Check(effects.Saturation == preset.Values[nameof(UniverseCostumise.Saturation)].GetDouble()
                    && effects.Intensity == preset.Values[nameof(UniverseCostumise.AtmosphereIntensity)].GetDouble(),
                    "Trying a preset did not send its values to the effect service");
                Check((double)page.GetPresetParameters()[nameof(UniverseCostumise.Saturation)]!["Value"]! == effects.Saturation,
                    "Displayed preset parameters differ from the values sent to the player");

                Pattern<IExpandCollapseProvider>(selector, PatternInterface.ExpandCollapse).Expand();
                await context.WaitForLayoutAsync();
                Check(ReferenceEquals(selector.SelectedItem, presetItem), "Reopening the preset dropdown replaced the active choice");
                Pattern<IExpandCollapseProvider>(selector, PatternInterface.ExpandCollapse).Collapse();
            }

            await VerifyPresetCatalogRefreshAsync(context, page, selector, effects, args);
            Check(edits == 0, "Refreshing and reapplying a saved preset emitted a manual parameter edit");

            var saturation = ((StackPanel)page.FindName("skPanel")).Children.OfType<Slider>()
                .Single(item => item.Name == nameof(UniverseCostumise.Saturation));
            Pattern<IRangeValueProvider>(saturation, PatternInterface.RangeValue).SetValue(1.5);
            await context.WaitAsync(() => effects.Saturation == 1.5 && edits == 1);
            Check((selector.SelectedItem as ComboBoxItem)?.Tag == null, "Manual editing did not switch the preset label to Custom");
            Invoke((Button)page.FindName("CancelPreset"));
            await context.WaitForLayoutAsync();
            Check(page.GetPresetParameters().ToJsonString() == before, "Cancel did not restore the parameters from before the first trial");
            Check(saved == await File.ReadAllTextAsync(effectPath), "Trying or cancelling presets changed the saved wallpaper config");
            Check(edits == 1, "Programmatic restoration emitted a manual parameter edit");
            context.Evidence["PresetSelectionTrialCancelVerified"] = true;
        }
        finally { page.ParametersChanged -= onEdited; }
    }

    private static async Task VerifyPresetCatalogRefreshAsync(UiTestContext context, GeneralEffect page,
        ComboBox selector, RecordingEffects effects, StartArgsWeb args) {
        Check(TestProcessEnvironment.IsEnabled && string.Equals(Constants.CommonPaths.AppDataDir,
            TestProcessEnvironment.DataRoot, StringComparison.OrdinalIgnoreCase), "Preset catalog tests require isolated app data");
        var store = new EffectPresetStore();
        var original = EffectPresets.Capture("UI preset " + Guid.NewGuid().ToString("N"),
            Enum.Parse<RuntimeType>(args.RuntimeType!), page.GetPresetParameters());
        original.Values[nameof(UniverseCostumise.Saturation)] = JsonSerializer.SerializeToElement(0.63);
        ComboBoxItem? FindItem() => selector.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, original.Id));
        async Task ReloadCatalogAsync(Func<bool> loaded) {
            var provider = Pattern<IExpandCollapseProvider>(selector, PatternInterface.ExpandCollapse);
            provider.Expand();
            try { await context.WaitAsync(loaded, "Refresh changed preset catalog"); }
            finally { provider.Collapse(); }
        }

        try {
            await store.SaveAsync(original);
            await ReloadCatalogAsync(() => FindItem() != null);
            var item = FindItem()!;
            selector.SelectedItem = item;
            await context.WaitAsync(() => effects.Saturation == 0.63);

            var renamed = original with { Name = "Renamed " + original.Name };
            await store.SaveAsync(renamed);
            await ReloadCatalogAsync(() => FindItem()?.DataContext is EffectPreset preset && preset.Name == renamed.Name);
            Check(ReferenceEquals(selector.SelectedItem, item), "Renaming a preset cleared its active selection");
            Check(effects.Saturation == 0.63, "Renaming a preset changed the live effect");

            var revised = renamed with { Values = new(renamed.Values) };
            revised.Values[nameof(UniverseCostumise.Saturation)] = JsonSerializer.SerializeToElement(1.13);
            await store.SaveAsync(revised);
            string beforeRefresh = page.GetPresetParameters().ToJsonString();
            await ReloadCatalogAsync(() => FindItem()?.DataContext is EffectPreset preset
                && preset.Values[nameof(UniverseCostumise.Saturation)].GetDouble() == 1.13
                && (selector.SelectedItem as ComboBoxItem)?.Tag == null);
            Check(effects.Saturation == 0.63 && page.GetPresetParameters().ToJsonString() == beforeRefresh,
                "Refreshing revised preset parameters changed the live trial before selection");

            selector.SelectedItem = FindItem();
            await context.WaitAsync(() => effects.Saturation == 1.13);
            Check(Equals((selector.SelectedItem as ComboBoxItem)?.Tag, original.Id), "The revised preset could not be selected again");
            Check((double)page.GetPresetParameters()[nameof(UniverseCostumise.Saturation)]!["Value"]! == 1.13,
                "Reselecting the revised preset did not update the displayed parameters");
            context.Evidence["PresetCatalogRefreshVerified"] = true;
        }
        finally { await store.DeleteAsync(original.Id); }
    }

    private static async Task<Slider> OpenIntensityAsync(UiTestContext context, DropDownButton group) {
        await context.WaitAsync(() => group.IsLoaded && group.ActualWidth > 0, "Load effect option button");
        group.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        await context.WaitForLayoutAsync();
        Pattern<IExpandCollapseProvider>(group, PatternInterface.ExpandCollapse).Expand();
        var slider = (GroupPanel(group)).Children.OfType<Slider>()
            .Single(control => control.Name == "AtmosphereIntensity");
        try {
            await context.WaitAsync(() => slider.IsLoaded && slider.ActualWidth > 0, "Open atmosphere options");
        }
        catch (TimeoutException ex) {
            context.Evidence["FlyoutState"] = new {
                GroupLoaded = group.IsLoaded, SliderLoaded = slider.IsLoaded,
                SliderWidth = slider.ActualWidth,
                ExpandState = Pattern<IExpandCollapseProvider>(group, PatternInterface.ExpandCollapse).ExpandCollapseState.ToString()
            };
            context.SaveFailureSnapshot("atmosphere-open-timeout");
            throw new InvalidOperationException($"Flyout state: groupLoaded={group.IsLoaded}, sliderLoaded={slider.IsLoaded}, " +
                $"sliderWidth={slider.ActualWidth}, expandState={Pattern<IExpandCollapseProvider>(group, PatternInterface.ExpandCollapse).ExpandCollapseState}", ex);
        }
        Check(slider.IsEnabled, "Intensity slider is disabled");
        return slider;
    }

    private sealed class RecordingEffects : IEffectService {
        public int? Atmosphere { get; private set; }
        public int? AtmosphereStyle { get; private set; }
        public double? Intensity { get; private set; }
        public double? Saturation { get; private set; }
        public bool? DepthOfField { get; private set; }
        public bool? FocusGuide { get; private set; }
        public void UpdateEffectValue<T>(EffectValueChanged<T> value) {
            if (value.PropertyName == "Atmosphere") Atmosphere = Convert.ToInt32(value.Value);
            if (value.PropertyName == "AtmosphereStyle") AtmosphereStyle = Convert.ToInt32(value.Value);
            if (value.PropertyName == "AtmosphereIntensity") Intensity = Convert.ToDouble(value.Value);
            if (value.PropertyName == nameof(UniverseCostumise.Saturation)) Saturation = Convert.ToDouble(value.Value);
            if (value.PropertyName == nameof(Picture3DCostumize.DepthOfField)) DepthOfField = Convert.ToBoolean(value.Value);
            if (value.PropertyName == ParallaxProperties.DepthOfFieldGuide) FocusGuide = Convert.ToBoolean(value.Value);
        }
    }

    private sealed class RecordingApply : IApplyService {
        public ApplyEventArgs? Args { get; private set; }
        public void OnApply(ApplyEventArgs args) => Args = args;
    }
}
