using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MusicDownloader.Core;

namespace MusicDownloader.App;

public partial class MainWindow
{
    private bool changingPreset, presetsReady;

    private void InitializePresets()
    {
        PresetLibrary.EnsureBuiltIns(settings);
        RefreshPresetPicker(settings.SelectedPresetId);
        foreach (var box in new[] { Destination, TargetLufsBox, FadeOutBox, CustomTemplateBox })
            box.TextChanged += (_, _) => UpdatePresetIndicator();
        foreach (var picker in new[] { MediaModePicker, AudioFormatPicker, AudioQualityPicker, VideoContainerPicker, VideoResolutionPicker, OutputTemplatePicker })
            picker.SelectionChanged += (_, _) => UpdatePresetIndicator();
        foreach (var check in new[] { NormalizeLoudnessCheck, EmbedArtCheck })
        {
            check.Checked += (_, _) => UpdatePresetIndicator();
            check.Unchecked += (_, _) => UpdatePresetIndicator();
        }
        presetsReady = true;
        UpdatePresetIndicator();
    }

    private void RefreshPresetPicker(string? selectedId)
    {
        changingPreset = true;
        try
        {
            Preset.ItemsSource = settings.DownloadPresets.ToArray();
            Preset.SelectedItem = settings.DownloadPresets.FirstOrDefault(p => p.Id == selectedId);
            if (Preset.SelectedItem == null && Preset.Items.Count > 0) Preset.SelectedIndex = 0;
        }
        finally { changingPreset = false; }
        UpdatePresetIndicator();
    }

    private void Preset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!presetsReady || changingPreset || Preset.SelectedItem is not DownloadPreset preset) return;
        if (!preset.Values.IsValid(out var error)) { Status.Text = error; UpdatePresetIndicator(); return; }
        ApplyPreset(preset);
        PersistPresets();
    }

    private void ApplyPreset(DownloadPreset preset)
    {
        changingPreset = true;
        try
        {
            preset.Values.Apply(settings);
            settings.SelectedPresetId = preset.Id;
            Destination.Text = settings.Destination;
            SelectByTag(MediaModePicker, settings.MediaMode.ToString());
            SelectByTag(AudioFormatPicker, settings.Format.ToString());
            SelectByTag(AudioQualityPicker, settings.Quality.ToString());
            SelectByTag(VideoContainerPicker, settings.VideoContainer.ToString());
            SelectByTag(VideoResolutionPicker, settings.VideoResolution.ToString());
            NormalizeLoudnessCheck.IsChecked = settings.NormalizeLoudness;
            TargetLufsBox.Text = settings.TargetLufs.ToString(CultureInfo.InvariantCulture);
            FadeOutBox.Text = settings.FadeOutSeconds.ToString(CultureInfo.InvariantCulture);
            EmbedArtCheck.IsChecked = settings.EmbedCoverArt;
            SelectByTag(OutputTemplatePicker, settings.OutputTemplatePreset.ToString());
            CustomTemplateBox.Text = settings.CustomOutputTemplate;
            UpdateMediaModeVisibility();
        }
        finally { changingPreset = false; }
        UpdatePresetIndicator();
    }

    private PresetValues? ReadPresetValues(out string? error)
    {
        if (!int.TryParse(TargetLufsBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lufs) ||
            !double.TryParse(FadeOutBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var fade))
        { error = "Enter valid loudness and fade-out values."; return null; }
        var audio = SelectedAudio;
        var quality = AudioQualityPicker.SelectedItem is ComboBoxItem { Tag: string q } ? Enum.Parse<AudioQuality>(q) : AudioQuality.Best;
        var template = OutputTemplatePicker.SelectedItem is ComboBoxItem { Tag: string t } ? Enum.Parse<OutputTemplatePreset>(t) : OutputTemplatePreset.TitleAndId;
        var values = new PresetValues(Destination.Text.Trim(), audio.Mode, audio.Format, quality, audio.Container, audio.Resolution,
            NormalizeLoudnessCheck.IsChecked == true, lufs, fade, EmbedArtCheck.IsChecked == true, template, CustomTemplateBox.Text.Trim());
        return values.IsValid(out error) ? values : null;
    }

    private void UpdatePresetIndicator()
    {
        if (!presetsReady || changingPreset || PresetStateText == null || Preset.SelectedItem is not DownloadPreset selected) return;
        var current = ReadPresetValues(out _);
        PresetStateText.Visibility = current == selected.Values ? Visibility.Collapsed : Visibility.Visible;
        PresetRenameMenu.IsEnabled = PresetDeleteMenu.IsEnabled = !selected.IsBuiltIn;
    }

    private void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        if (ReadPresetValues(out var error) is not { } values) { Status.Text = error; return; }
        PromptPresetName("Save as preset", "", name =>
        {
            var preset = PresetLibrary.Add(settings, name, values);
            values.Apply(settings);
            RefreshPresetPicker(preset.Id);
            PersistPresets();
        });
    }

    private void RenamePreset_Click(object sender, RoutedEventArgs e)
    {
        if (Preset.SelectedItem is not DownloadPreset { IsBuiltIn: false } preset) return;
        PromptPresetName("Rename preset", preset.Name, name =>
        {
            PresetLibrary.Rename(settings, preset.Id, name);
            RefreshPresetPicker(preset.Id);
            PersistPresets();
        });
    }

    private void DeletePreset_Click(object sender, RoutedEventArgs e)
    {
        if (Preset.SelectedItem is not DownloadPreset { IsBuiltIn: false } preset) return;
        if (MessageBox.Show(this, $"Remove preset '{preset.Name}'? Downloaded files are not affected.", "Delete preset", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        PresetLibrary.Remove(settings, preset.Id);
        // Keep current controls; the replacement preset is visibly marked modified if different.
        RefreshPresetPicker(settings.SelectedPresetId);
        PersistPresets();
    }

    private void PersistPresets()
    {
        try { storage.Save("settings.json", settings); }
        catch (Exception) { Status.Text = "Could not save presets. Try saving settings again."; }
    }

    private void PromptPresetName(string title, string initialName, Action<string> save)
    {
        var name = new TextBox { Text = initialName, Width = (double)FindResource("DialogFieldWidth"), MaxLength = 60 };
        var notice = new TextBlock { Margin = Gap("GapTopSm"), Style = (Style)FindResource("SecondaryText") };
        var accept = new Button { Content = "Save", IsDefault = true, Style = (Style)FindResource("PrimaryButton") };
        var buttons = DialogButtons();
        buttons.Children.Add(accept);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Margin = Gap("GapNone") });
        var dialog = CreateDialog(title, new StackPanel { Margin = Gap("DialogInset"), Children = { name, notice, buttons } });
        dialog.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        accept.Click += (_, _) =>
        {
            try { save(name.Text); dialog.DialogResult = true; }
            catch (ArgumentException ex) { notice.Text = ex.Message; }
        };
        dialog.ShowDialog();
    }
}
