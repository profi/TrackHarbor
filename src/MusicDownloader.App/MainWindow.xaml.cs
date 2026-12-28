using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Data.Sqlite;
using MusicDownloader.Core;
using DragDeltaEventArgs = System.Windows.Controls.Primitives.DragDeltaEventArgs;

namespace MusicDownloader.App;

public partial class MainWindow : Window
{
    // Keep the original data directory so rebranding preserves settings and download history.
    private readonly Storage storage = new(ResolveDataRoot());
    private static string ResolveDataRoot()
    {
        // Explicit developer/test profile; normal launches keep the existing user data location.
        var profile = Environment.GetEnvironmentVariable("TRACKHARBOR_DATA_ROOT");
        return !string.IsNullOrWhiteSpace(profile) && Path.IsPathFullyQualified(profile)
            ? Path.GetFullPath(profile) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicDownloader");
    }
    private readonly AppSettings settings;
    private readonly InboxStore inbox;
    private readonly ChromeRegistration chrome;
    private int unreadInboxCount;
    private readonly ObservableCollection<Track> tracks = new();
    private CancellationTokenSource? operation;
    public MainWindow()
    {
        settings = storage.Read<AppSettings>("settings.json") ?? new();
        inbox = new InboxStore(Path.Combine(storage.Root, "inbox.db"));
        chrome = new ChromeRegistration(storage.Root, AppContext.BaseDirectory);
        ThemeManager.Apply(settings.ThemeMode);
        InitializeComponent();
        AppVersionText.Text = "TrackHarbor v" + (typeof(MainWindow).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? typeof(MainWindow).Assembly.GetName().Version?.ToString(3));
        ThemeManager.Attach(this);
        ShowSavedTheme();
        TracksGrid.ItemsSource = tracks;
        tracks.CollectionChanged += (_, _) => UpdateQueueCount();
        Destination.Text = settings.Destination;
        EnginePath.Text = settings.EnginePath;
        FfmpegPath.Text = settings.FfmpegPath;
        RuntimePath.Text = settings.JavaScriptRuntimePath;
        UseArchive.IsChecked = settings.UseArchive;
        SelectByTag(AudioFormatPicker, settings.Format.ToString());
        SelectByTag(AudioQualityPicker, settings.Quality.ToString());
        EmbedArtCheck.IsChecked = settings.EmbedCoverArt;
        SelectByTag(SearchProviderPicker, settings.SearchProvider.ToString());
        SearchLimitBox.Text = Math.Clamp(settings.SearchLimit, 1, 50).ToString();
        SponsorBlockCheck.IsChecked = settings.RemoveSponsorSegments;
        SponsorBlockBox.Text = settings.SponsorBlockCategories;
        NormalizeLoudnessCheck.IsChecked = settings.NormalizeLoudness;
        TargetLufsBox.Text = settings.TargetLufs.ToString();
        FadeOutBox.Text = settings.FadeOutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        SelectByTag(LyricsModePicker, settings.LyricsMode.ToString());
        LyricsLangsBox.Text = settings.LyricsLanguages;
        SelectByTag(AuthModePicker, settings.AuthMode.ToString());
        SelectByTag(CookieBrowserPicker, settings.CookieBrowser);
        CookieFileBox.Text = settings.CookieFilePath;
        LimitRateBox.Text = settings.LimitRate;
        RetriesBox.Text = settings.Retries.ToString();
        SleepMinBox.Text = settings.SleepMinSeconds.ToString();
        SleepMaxBox.Text = settings.SleepMaxSeconds.ToString();
        SelectByTag(OutputTemplatePicker, settings.OutputTemplatePreset.ToString());
        CustomTemplateBox.Text = settings.CustomOutputTemplate;
        CleanMetadataCheck.IsChecked = settings.CleanMetadata;
        InferArtistCheck.IsChecked = settings.InferArtistFromTitle;
        MinDurationBox.Text = settings.MinDurationSeconds.ToString();
        MaxDurationBox.Text = settings.MaxDurationSeconds.ToString();
        SelectByTag(MediaModePicker, settings.MediaMode.ToString());
        SelectByTag(VideoContainerPicker, settings.VideoContainer.ToString());
        SelectByTag(VideoResolutionPicker, settings.VideoResolution.ToString());
        ConcurrencyBox.Text = Math.Clamp(settings.MaxConcurrentDownloads, 1, 4).ToString();
        UpdateMediaModeVisibility();
        UpdateQueueCount();
        RefreshChromeStatus();
        RefreshInbox();
        InitializeQueuePersistence();
        InitializeHistory();
        InitializePresets();
        InitializeWatcher();
        Activated += (_, _) => { RefreshInbox(reportNew: true); RefreshChromeStatus(); };
        Loaded += async (_, _) => await DetectToolsAsync();
    }
    private void SaveSettings()
    {
        settings.EnginePath = EnginePath.Text.Trim();
        settings.FfmpegPath = FfmpegPath.Text.Trim();
        settings.JavaScriptRuntimePath = RuntimePath.Text.Trim();
        if (!Path.IsPathFullyQualified(Destination.Text.Trim())) throw new InvalidOperationException("Choose an absolute destination path.");
        settings.Destination = Destination.Text.Trim();
        if (Preset.SelectedItem is DownloadPreset { Id: DownloadPreset.MixxxId }) settings.MixxxDestination = settings.Destination;
        if (Preset.SelectedItem is DownloadPreset activePreset) settings.SelectedPresetId = activePreset.Id;
        settings.UseArchive = UseArchive.IsChecked == true;
        var audio = SelectedAudio;
        settings.Format = audio.Format;
        // Keep the last quality when the format has none (FLAC, WAV), so switching back restores it.
        if (audio.SupportsQuality) settings.Quality = audio.Quality;
        settings.EmbedCoverArt = EmbedArtCheck.IsChecked == true;
        if (SearchProviderPicker.SelectedItem is ComboBoxItem { Tag: string providerTag } &&
            Enum.TryParse<SearchProvider>(providerTag, out var provider))
            settings.SearchProvider = provider;
        if (int.TryParse(SearchLimitBox.Text.Trim(), out var searchLimit))
            settings.SearchLimit = Math.Clamp(searchLimit, 1, 50);

        settings.RemoveSponsorSegments = SponsorBlockCheck.IsChecked == true;
        var sbRaw = SponsorBlockBox.Text.Trim();
        if (settings.RemoveSponsorSegments)
        {
            if (!SponsorBlock.TryValidate(sbRaw, out var sbNormalized, out var sbError))
                throw new InvalidOperationException(sbError!);
            settings.SponsorBlockCategories = sbNormalized;
        }
        else if (!string.IsNullOrWhiteSpace(sbRaw))
        {
            settings.SponsorBlockCategories = sbRaw;
        }

        settings.NormalizeLoudness = NormalizeLoudnessCheck.IsChecked == true;
        if (int.TryParse(TargetLufsBox.Text.Trim(), out var lufs))
            settings.TargetLufs = Math.Clamp(lufs, -30, -5);
        if (double.TryParse(FadeOutBox.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fade) && fade >= 0)
            settings.FadeOutSeconds = Math.Clamp(fade, 0, 60);

        if (LyricsModePicker.SelectedItem is ComboBoxItem { Tag: string lyricsTag } &&
            Enum.TryParse<LyricsMode>(lyricsTag, out var lyricsMode))
            settings.LyricsMode = lyricsMode;
        if (!LyricsHelper.TryValidateLanguages(LyricsLangsBox.Text.Trim(), out var lyricsLangs, out var lyricsError))
            throw new InvalidOperationException(lyricsError!);
        settings.LyricsLanguages = lyricsLangs;

        if (AuthModePicker.SelectedItem is ComboBoxItem { Tag: string authTag } &&
            Enum.TryParse<AuthMode>(authTag, out var authMode))
            settings.AuthMode = authMode;
        if (CookieBrowserPicker.SelectedItem is ComboBoxItem { Tag: string browserTag })
            settings.CookieBrowser = browserTag;
        settings.CookieFilePath = CookieFileBox.Text.Trim();
        if (!AuthOptions.TryBuildArgs(settings.AuthMode, settings.CookieBrowser, settings.CookieFilePath, out _, out var authError))
            throw new InvalidOperationException(authError!);

        settings.LimitRate = LimitRateBox.Text.Trim();
        if (!int.TryParse(RetriesBox.Text.Trim(), out var retries))
            throw new InvalidOperationException("Retries must be a whole number (0–20).");
        if (!int.TryParse(SleepMinBox.Text.Trim(), out var sleepMin))
            throw new InvalidOperationException("Min sleep interval must be a whole number (0–60).");
        if (!int.TryParse(SleepMaxBox.Text.Trim(), out var sleepMax))
            throw new InvalidOperationException("Max sleep interval must be a whole number (0–120).");
        if (!NetworkOptions.TryBuildArgs(settings.LimitRate, retries, sleepMin, sleepMax, out _, out var networkError))
            throw new InvalidOperationException(networkError!);
        settings.Retries = retries;
        settings.SleepMinSeconds = sleepMin;
        settings.SleepMaxSeconds = sleepMax;

        if (OutputTemplatePicker.SelectedItem is ComboBoxItem { Tag: string templateTag } &&
            Enum.TryParse<OutputTemplatePreset>(templateTag, out var templatePreset))
            settings.OutputTemplatePreset = templatePreset;
        settings.CustomOutputTemplate = CustomTemplateBox.Text.Trim();
        if (!OutputTemplate.TryResolve(settings.OutputTemplatePreset, settings.CustomOutputTemplate, default, null, out _, out var templateError))
            throw new InvalidOperationException(templateError!);

        settings.CleanMetadata = CleanMetadataCheck.IsChecked == true;
        settings.InferArtistFromTitle = InferArtistCheck.IsChecked == true;

        if (!int.TryParse(MinDurationBox.Text.Trim(), out var minDur))
            throw new InvalidOperationException("Min duration must be a whole number of seconds.");
        if (!int.TryParse(MaxDurationBox.Text.Trim(), out var maxDur))
            throw new InvalidOperationException("Max duration must be a whole number of seconds.");
        if (!DurationFilter.TryBuildExpression(minDur, maxDur, out _, out var durationError))
            throw new InvalidOperationException(durationError!);
        settings.MinDurationSeconds = minDur;
        settings.MaxDurationSeconds = maxDur;

        if (MediaModePicker.SelectedItem is ComboBoxItem { Tag: string modeTag } &&
            Enum.TryParse<MediaMode>(modeTag, out var mode))
            settings.MediaMode = mode;
        if (VideoContainerPicker.SelectedItem is ComboBoxItem { Tag: string containerTag } &&
            Enum.TryParse<VideoContainer>(containerTag, out var container))
            settings.VideoContainer = container;
        if (VideoResolutionPicker.SelectedItem is ComboBoxItem { Tag: string resTag } &&
            Enum.TryParse<VideoResolution>(resTag, out var res))
            settings.VideoResolution = res;

        if (!int.TryParse(ConcurrencyBox.Text.Trim(), out var concurrency))
            throw new InvalidOperationException("Parallel downloads must be a number from 1 to 4.");
        settings.MaxConcurrentDownloads = Math.Clamp(concurrency, 1, 4);
        if (WatchIntervalPicker?.SelectedItem is ComboBoxItem { Tag: string intervalTag } && Enum.TryParse<WatchInterval>(intervalTag, out var interval))
            settings.WatchedPlaylistInterval = interval;

        storage.Save("settings.json", settings);
    }
    // An unknown or missing saved value leaves the picker on its first item.
    private static void SelectByTag(ComboBox picker, string tag)
    {
        var match = picker.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == tag);
        if (match != null) picker.SelectedItem = match;
    }
    private async Task Execute(Func<YtDlpEngine, CancellationToken, Task> action, bool requiresFfmpeg = true)
    {
        if (operation != null) return;
        operation = new();
        InputPanel.IsEnabled = OptionsPanel.IsEnabled = QueueActions.IsEnabled = SettingsPanel.IsEnabled = TracksGrid.IsEnabled = false;
        CancelButton.IsEnabled = true;
        try
        {
            await StopWatchCheckAsync();
            SaveSettings();
            var engine = new YtDlpEngine(settings, storage);
            if (requiresFfmpeg) engine.Validate();
            await action(engine, operation.Token);
        }
        catch (OperationCanceledException) { Status.Text = "Cancelled. Queued items remain ready; partial downloads can resume."; }
        catch (InvalidOperationException ex) { Status.Text = ex.Message; }
        catch (Exception) { Status.Text = "Operation failed. Check tool paths, destination permissions, and source availability."; }
        finally { operation.Dispose(); operation = null; InputPanel.IsEnabled = OptionsPanel.IsEnabled = QueueActions.IsEnabled = SettingsPanel.IsEnabled = TracksGrid.IsEnabled = true; CancelButton.IsEnabled = false; }
    }
    private LinkScan ReadLinks()
    {
        var scan = LinkScan.Parse(Links.Text);
        if (scan.Sources.Count == 0)
            throw new InvalidOperationException(scan.ClipErrors.FirstOrDefault() ?? "Paste text with at least one HTTP or HTTPS link.");
        return scan;
    }
    private void KeepUnusedLines(IEnumerable<string> lines) => Links.Text = string.Join(Environment.NewLine, lines);

    private void Links_TextChanged(object sender, TextChangedEventArgs e)
    {
        LinkSummary.Text = LinkScan.Parse(Links.Text).Summary;
        LinkSummary.Visibility = LinkSummary.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SaveToInbox_Click(object sender, RoutedEventArgs e)
    {
        var scan = LinkScan.Parse(Links.Text);
        InboxTab.IsSelected = true;
        var urls = scan.Sources.Where(source => source.Clip == null).Select(source => source.Url).ToArray();
        var clipLines = scan.Sources.Select(source => source.ClipLine).OfType<string>().ToArray();
        if (urls.Length == 0)
        {
            InboxNotice.Text = clipLines.Length > 0 ? "Use Add links to queue to keep pasted clip times." : "Paste one or more HTTP or HTTPS links to save.";
            return;
        }

        int saved;
        try
        {
            var capturedAt = DateTimeOffset.UtcNow;
            saved = inbox.Save(urls.Select(url => new InboxCapture(Guid.NewGuid(), url, capturedAt)));
        }
        catch (SqliteException)
        {
            InboxNotice.Text = "Could not save links to the inbox. Your pasted links are still available to retry.";
            return;
        }

        KeepUnusedLines(scan.LinesWithoutLinks.Concat(clipLines));
        var message = saved == 1 ? "Saved 1 link." : $"Saved {saved} links.";
        if (saved < urls.Length)
            message += $" {urls.Length - saved} already in the inbox.";
        if (scan.LinesWithoutLinks.Count > 0)
            message += $" Unprocessed lines remain in the paste box ({scan.LinesWithoutLinks.Count}).";
        if (clipLines.Length > 0)
            message += " Pasted clips are still in the paste box. Use Add links to queue to keep their times.";
        RefreshInbox(message);
    }

    private void RefreshInbox(string? message = null, bool reportNew = false)
    {
        try
        {
            var entries = inbox.Read();
            var oldEntries = InboxGrid.ItemsSource as IReadOnlyList<InboxCapture>;
            var selected = (InboxGrid.SelectedItem as InboxCapture)?.RequestId;
            if (reportNew && oldEntries != null && oldEntries.SequenceEqual(entries)) return;
            InboxGrid.ItemsSource = entries;
            InboxGrid.SelectedItem = entries.FirstOrDefault(entry => entry.RequestId == selected);
            if (reportNew && oldEntries != null)
            {
                var known = oldEntries.Select(entry => entry.RequestId).ToHashSet();
                var arrivals = entries.Count(entry => !known.Contains(entry.RequestId));
                if (arrivals > 0)
                {
                    message = arrivals == 1 ? "1 new link in the inbox." : $"{arrivals} new links in the inbox.";
                    if (!InboxTab.IsSelected)
                    {
                        unreadInboxCount += arrivals;
                        InboxTab.Header = $"Inbox (+{unreadInboxCount})";
                    }
                }
            }
            InboxNotice.Text = message ?? (entries.Count == 0 ? "Paste links above and choose Save to inbox." : "");
        }
        catch (SqliteException)
        {
            InboxNotice.Text = string.IsNullOrEmpty(message)
                ? "Could not load the inbox."
                : message + " Could not refresh the inbox.";
        }
    }

    private void CopyInboxLink_Click(object sender, RoutedEventArgs e)
    {
        if (InboxGrid.SelectedItem is not InboxCapture capture)
        {
            InboxNotice.Text = "Select a link to copy.";
            return;
        }
        try
        {
            Clipboard.SetText(capture.Url);
            InboxNotice.Text = "Copied link to the clipboard.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            InboxNotice.Text = "The clipboard is busy. Try copying again.";
        }
    }

    private void RemoveInboxLink_Click(object sender, RoutedEventArgs e)
    {
        if (InboxGrid.SelectedItem is not InboxCapture capture)
        {
            InboxNotice.Text = "Select a link to remove.";
            return;
        }
        RemoveInboxLink(capture);
    }

    private void RemoveInboxRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: DataGridRow { Item: InboxCapture capture } } })
            RemoveInboxLink(capture);
    }

    private void RemoveInboxLink(InboxCapture capture)
    {
        try
        {
            var removed = inbox.Remove(capture.RequestId);
            RefreshInbox(removed ? "Removed the saved link." : "This link is no longer in the inbox.");
        }
        catch (SqliteException)
        {
            InboxNotice.Text = "Could not remove the saved link. Try again.";
        }
    }

    private void InboxTab_Selected(object sender, RoutedEventArgs e)
    {
        if (e.Source is not TabControl tabs) return;
        if (InboxTab != null && tabs.SelectedItem == InboxTab)
        {
            unreadInboxCount = 0;
            InboxTab.Header = "Inbox";
        }
        if (SettingsTab != null && tabs.SelectedItem == SettingsTab)
            RefreshChromeStatus();
        if (HistoryTab != null && tabs.SelectedItem == HistoryTab)
            RefreshHistory();
    }

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag } || !Enum.TryParse<MusicDownloader.Core.ThemeMode>(tag, out var mode)) return;
        if (mode == settings.ThemeMode) return;
        settings.ThemeMode = mode;
        ThemeManager.Apply(mode);
        // Save directly: SaveSettings also validates unrelated fields and would reject the change.
        try { storage.Save("settings.json", settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = "Theme changed, but the choice could not be saved."; }
    }

    private void ShowSavedTheme()
    {
        var picker = settings.ThemeMode switch
        {
            MusicDownloader.Core.ThemeMode.Dark => DarkThemeButton,
            MusicDownloader.Core.ThemeMode.System => SystemThemeButton,
            _ => LightThemeButton
        };
        picker.IsChecked = true;
    }

    private void MoreActions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void QueueFilter_Changed(object sender, TextChangedEventArgs e)
        => RefreshQueueFilter();

    private void FailedOnly_Changed(object sender, RoutedEventArgs e) => RefreshQueueFilter();

    private void RefreshQueueFilter()
    {
        var view = CollectionViewSource.GetDefaultView(tracks);
        if (view == null) return;
        var query = QueueFilterBox?.Text.Trim() ?? "";
        var failedOnly = FailedOnlyCheck?.IsChecked == true;
        if (query.Length == 0 && !failedOnly)
        {
            view.Filter = null;
        }
        else
        {
            view.Filter = item => item is Track t && (!failedOnly || t.State == "Failed") &&
                (query.Length == 0 || t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 t.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 t.State.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 t.Detail.Contains(query, StringComparison.OrdinalIgnoreCase));
        }
        UpdateQueueCount();
    }

    private void UpdateQueueCount()
    {
        if (QueueCountText == null) return;
        var total = tracks.Count;
        var selected = tracks.Count(t => t.Selected && !t.IsCollection);
        QueueCountText.Text = total == 1 ? $"1 item · {selected} selected" : $"{total} items · {selected} selected";
        if (ClearSelectedButton != null)
            ClearSelectedButton.IsEnabled = TracksGrid?.Items.OfType<Track>().Any(track => track.Selected) == true;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.UnicodeText) || e.Data.GetDataPresent(DataFormats.Text)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void MainLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged)
        {
            const double heightReservedForOtherControls = 560;
            Links.MaxHeight = Math.Max(Links.MinHeight, e.NewSize.Height - heightReservedForOtherControls);
        }
    }

    private void LinksResizeGrip_DragDelta(object sender, DragDeltaEventArgs e)
        => ResizeLinks(e.VerticalChange);

    private void LinksResizeGrip_KeyDown(object sender, KeyEventArgs e)
    {
        const double resizeStep = 16;
        if (e.Key == Key.Up)
            ResizeLinks(-resizeStep);
        else if (e.Key == Key.Down)
            ResizeLinks(resizeStep);
        else
            return;

        e.Handled = true;
    }

    private void ResizeLinks(double change)
        => Links.Height = Math.Clamp(Links.ActualHeight + change, Links.MinHeight, Links.MaxHeight);

    private void Window_Drop(object sender, DragEventArgs e)
    {
        var text = e.Data.GetData(DataFormats.UnicodeText) as string ?? e.Data.GetData(DataFormats.Text) as string;
        if (string.IsNullOrWhiteSpace(text)) return;
        // Settings hides the paste field, so show it before adding to it.
        if (SettingsTab.IsSelected) QueueTab.IsSelected = true;
        var existing = Links.Text.Trim();
        Links.Text = existing.Length == 0 ? text.Trim() : existing + Environment.NewLine + text.Trim();
        Links.Focus();
        Links.CaretIndex = Links.Text.Length;
        Status.Text = "Dropped link(s) into the input box.";
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            QueueTab.IsSelected = true;
            QueueFilterBox.Focus();
            QueueFilterBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && QueueTab.IsSelected && operation == null)
        {
            Download_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None && InboxTab.IsSelected &&
                 Keyboard.FocusedElement is not TextBox && InboxGrid.SelectedItem != null)
        {
            RemoveInboxLink_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private AudioSelection SelectedAudio
    {
        get
        {
            var mode = MediaModePicker?.SelectedItem is ComboBoxItem { Tag: string modeName }
                ? Enum.Parse<MediaMode>(modeName) : MediaMode.Audio;
            var container = VideoContainerPicker?.SelectedItem is ComboBoxItem { Tag: string containerName }
                ? Enum.Parse<VideoContainer>(containerName) : VideoContainer.Mp4;
            var resolution = VideoResolutionPicker?.SelectedItem is ComboBoxItem { Tag: string resName }
                ? Enum.Parse<VideoResolution>(resName) : VideoResolution.Best;
            var format = AudioFormatPicker?.SelectedItem is ComboBoxItem { Tag: string formatName }
                ? Enum.Parse<AudioFormat>(formatName) : AudioFormat.Mp3;
            var quality = AudioQualityPicker?.SelectedItem is ComboBoxItem { Tag: string qualityName }
                ? Enum.Parse<AudioQuality>(qualityName) : AudioQuality.Best;
            var baseSelection = new AudioSelection(format, Mode: mode, Container: container, Resolution: resolution);
            var sb = SponsorBlockCheck?.IsChecked == true ? SponsorBlockBox?.Text.Trim() : null;
            var proc = mode == MediaMode.Audio && (NormalizeLoudnessCheck?.IsChecked == true || settings.FadeOutSeconds > 0)
                ? new AudioProcessing(NormalizeLoudnessCheck?.IsChecked == true, settings.TargetLufs, settings.FadeOutSeconds)
                : null;
            if (proc is { IsActive: false }) proc = null;
            return baseSelection with
            {
                Quality = baseSelection.SupportsQuality ? quality : AudioQuality.Best,
                SplitChapters = mode == MediaMode.Audio && SplitChaptersCheck?.IsChecked == true,
                SponsorBlockCategories = string.IsNullOrWhiteSpace(sb) ? null : sb,
                Processing = proc
            };
        }
    }

    private void MediaMode_Changed(object sender, SelectionChangedEventArgs e) => UpdateMediaModeVisibility();

    private void UpdateMediaModeVisibility()
    {
        var isVideo = MediaModePicker?.SelectedItem is ComboBoxItem { Tag: "Video" };
        if (AudioFormatPanel != null) AudioFormatPanel.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;
        if (AudioQualityPanel != null) AudioQualityPanel.Visibility = !isVideo && SelectedAudio.SupportsQuality ? Visibility.Visible : Visibility.Collapsed;
        if (VideoOptionsPanel != null) VideoOptionsPanel.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
        UpdateEmbedArtNote();
    }

    private void AudioFormat_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (AudioQualityPanel != null)
            AudioQualityPanel.Visibility = SelectedAudio.SupportsQuality ? Visibility.Visible : Visibility.Collapsed;
        UpdateEmbedArtNote();
    }

    private void EmbedArt_Changed(object sender, RoutedEventArgs e) => UpdateEmbedArtNote();

    // Best is only known per track, so the note covers WAV, the one format that never holds art.
    private void UpdateEmbedArtNote()
    {
        if (EmbedArtNote != null && EmbedArtCheck != null)
            EmbedArtNote.Visibility = EmbedArtCheck.IsChecked == true && SelectedAudio.Format == AudioFormat.Wav ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task Download(YtDlpEngine engine, CancellationToken token, bool retry, IReadOnlyList<Track>? scope = null, AudioSelection? audio = null, bool includeUnchecked = false)
    {
        TracksGrid.CommitEdit();
        var rows = scope ?? tracks.ToList();
        var selected = rows.Count(t => (t.Selected || includeUnchecked) && !t.IsCollection);
        if (Filename.Text.Trim().Length > 0 && selected != 1)
            throw new InvalidOperationException("An optional filename requires exactly one selected track.");
        Status.Text = "Working through the selected queue…";
        var effectiveAudio = audio ?? SelectedAudio;
        await new DownloadQueue(engine, history).RunAsync(rows, new(settings.Destination, Filename.Text.Trim(), settings.UseArchive, effectiveAudio, settings.EmbedCoverArt, settings.LyricsMode, settings.LyricsLanguages), retry, token, settings.MaxConcurrentDownloads, includeUnchecked);
        RefreshHistory();
        Status.Text = $"Run finished: {rows.Count(t => t.State == "Completed")} completed, {rows.Count(t => t.State == "Skipped")} skipped, {rows.Count(t => t.State == "Failed")} failed, {rows.Count(t => t.State == "Missing file")} missing. " + (Preset.SelectedItem is DownloadPreset { Id: DownloadPreset.MixxxId } ? "Export .m3u8 to finish your Mixxx playlist." : "");
    }
    private async void QuickDownload_Click(object sender, RoutedEventArgs e) => await ProcessPaste(InputAction.Download);
    private async void Add_Click(object sender, RoutedEventArgs e) => await ProcessPaste(InputAction.Queue);
    private async void Preview_Click(object sender, RoutedEventArgs e) => await ProcessPaste(InputAction.Preview);
    private async void Search_Click(object sender, RoutedEventArgs e) => await Execute(async (engine, token) =>
    {
        var query = Links.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(query))
            throw new InvalidOperationException("Enter a search query in the input box.");
        Status.Text = $"Searching {settings.SearchProvider}…";
        var results = await engine.SearchAsync(query, settings.SearchProvider, settings.SearchLimit, token);
        ShowSearchResults(query, settings.SearchProvider, results);
        Status.Text = results.Count == 0 ? $"No results found for {query}." : $"Found {results.Count} results for {query}.";
    }, requiresFfmpeg: false);
    private async void Download_Click(object sender, RoutedEventArgs e) => await Execute((engine, token) =>
    {
        return Download(engine, token, false, audio: SelectedAudio with { Clip = ReadDefaultClip() });
    });
    private async void Retry_Click(object sender, RoutedEventArgs e) => await Execute((engine, token) => Download(engine, token, true));
    private async void DownloadTrack_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Parent: ContextMenu { PlacementTarget: DataGridRow { Item: Track { CanSetClip: true } track } } })
            return;

        await Execute((engine, token) => Download(engine, token, false, [track],
            SelectedAudio with { Clip = track.Clip ?? ReadDefaultClip() }, includeUnchecked: true));
    }
    private async void Expand_Click(object sender, RoutedEventArgs e)
    {
        if (TracksGrid.SelectedItem is not Track track || !track.IsCollection) { Status.Text = "Choose a collection row to expand."; return; }
        await Execute(async (engine, token) =>
        {
            var entries = await engine.PreviewAsync(track.Url, true, token);
            var index = tracks.IndexOf(track);
            tracks.RemoveAt(index);
            foreach (var entry in entries)
            {
                entry.Selected = false;
                entry.Clip = track.Clip;
                MarkArchived(entry, entry.ApplyClip(SelectedAudio));
                tracks.Insert(index++, entry);
            }
            Status.Text = "Collection expanded in source order. Select the tracks you want.";
        });
    }
    private void SelectAll_Click(object sender, RoutedEventArgs e) { foreach (var t in tracks) t.Selected = !t.IsCollection; UpdateQueueCount(); }
    private void SelectNone_Click(object sender, RoutedEventArgs e) { foreach (var t in tracks) t.Selected = false; UpdateQueueCount(); }
    private void Clear_Click(object sender, RoutedEventArgs e) { tracks.Clear(); UpdateQueueCount(); }
    private void ClearSelected_Click(object sender, RoutedEventArgs e)
    {
        if (operation != null || !TracksGrid.CommitEdit()) return;
        var selected = TracksGrid.Items.OfType<Track>().Where(track => track.Selected).ToArray();
        foreach (var track in selected)
            tracks.Remove(track);
        if (selected.Length > 0)
            Status.Text = selected.Length == 1 ? "Removed 1 item from the queue." : $"Removed {selected.Length} items from the queue.";
    }

    private void RemoveQueueRow_Click(object sender, RoutedEventArgs e)
    {
        if (operation == null &&
            sender is MenuItem { Parent: ContextMenu { PlacementTarget: DataGridRow { Item: Track track } } } &&
            TracksGrid.CommitEdit() && tracks.Remove(track))
            Status.Text = "Removed 1 item from the queue.";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => operation?.Cancel();
    private void CopyError_Click(object sender, RoutedEventArgs e)
    {
        var track = TracksGrid.SelectedItem as Track ?? tracks.LastOrDefault(t => t.State == "Failed");
        CopyDetails(track);
    }
    private void CopyRowDetails_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: DataGridRow { Item: Track track } } })
            CopyDetails(track);
    }
    private void CopyCommand_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Parent: ContextMenu { PlacementTarget: DataGridRow { Item: Track track } } })
            return;
        try
        {
            var engine = new YtDlpEngine(settings, storage);
            var audio = SelectedAudio with { Clip = track.Clip ?? ReadDefaultClip() };
            var options = new DownloadOptions(settings.Destination, Filename.Text.Trim(), settings.UseArchive, audio, settings.EmbedCoverArt, settings.LyricsMode, settings.LyricsLanguages);
            var command = engine.PreviewCommand(track, options);
            Clipboard.SetText(command);
            Status.Text = "Copied redacted yt-dlp command to the clipboard.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Status.Text = "The clipboard is busy. Try copying again.";
        }
        catch (InvalidOperationException ex)
        {
            Status.Text = ex.Message;
        }
    }
    private void CopyDetails(Track? track)
    {
        if (track == null || string.IsNullOrWhiteSpace(track.Detail))
        {
            Status.Text = "Select a row with details to copy.";
            return;
        }
        try
        {
            Clipboard.SetText(track.Detail);
            Status.Text = "Copied details to the clipboard.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Status.Text = "The clipboard is busy. Try copying again.";
        }
    }
    private void Browse_Click(object sender, RoutedEventArgs e) { using var dialog = new System.Windows.Forms.FolderBrowserDialog(); if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) Destination.Text = dialog.SelectedPath; }
    private void BrowseCookieFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Cookie files|*.txt|All files|*.*", Title = "Choose a Netscape cookies.txt file" };
        if (dialog.ShowDialog(this) == true) CookieFileBox.Text = dialog.FileName;
    }
    private async void CheckTools_Click(object sender, RoutedEventArgs e) => await DetectToolsAsync();
    private async void UpdateEngine_Click(object sender, RoutedEventArgs e) => await Execute(async (engine, token) =>
    {
        Status.Text = "Updating yt-dlp…";
        var result = await engine.UpdateAsync(token);
        Status.Text = result.Message;
    });
    private void OpenFile_Click(object sender, RoutedEventArgs e) { if (TracksGrid.SelectedItem is Track t && File.Exists(t.LocalPath)) Open(t.LocalPath); else Status.Text = "Select a row with a verified local file."; }
    private void Locate_Click(object sender, RoutedEventArgs e)
    {
        if (operation != null) return;
        if (TracksGrid.SelectedItem is not Track track || track.IsCollection || string.IsNullOrWhiteSpace(track.Id)) { Status.Text = "Choose a resolved track first. Download or preview it to establish its source ID."; return; }
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Audio files|*.mp3;*.flac;*.m4a;*.wav;*.ogg;*.opus;*.aac|All files|*.*", Title = "Choose the existing local file for this track" };
        if (dialog.ShowDialog(this) != true) return;
        var audio = track.LastAudioSelection ?? track.ApplyClip(SelectedAudio);
        if (!audio.MatchesFile(dialog.FileName))
        {
            Status.Text = $"Choose a file in {audio.Format.ToString().ToUpperInvariant()} format for this audio version.";
            return;
        }
        try { storage.Remember(track, audio, dialog.FileName); track.LastAudioSelection = audio; track.LocalPath = dialog.FileName; track.State = "Skipped"; track.Detail = "Existing file explicitly located by you."; }
        catch (Exception) { Status.Text = "Could not save this file association."; }
    }
    private void OpenFolder_Click(object sender, RoutedEventArgs e) { var path = TracksGrid.SelectedItem is Track t && File.Exists(t.LocalPath) ? Path.GetDirectoryName(t.LocalPath) : Destination.Text; if (path != null && Directory.Exists(path)) Open(path); }
    private void Open(string path) { try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception) { Status.Text = "Windows could not open this path."; } }
    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (operation != null) { Status.Text = "Wait for the queue to finish before exporting."; return; }
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "UTF-8 playlist (*.m3u8)|*.m3u8", FileName = "DJ Set " + DateTime.Now.ToString("yyyy-MM-dd") + ".m3u8", InitialDirectory = Directory.Exists(Destination.Text) ? Destination.Text : null };
        if (dialog.ShowDialog(this) != true) return;
        try { var omitted = PlaylistExporter.Export(dialog.FileName, tracks); Status.Text = $"Playlist saved in selected source order. {omitted} selected items omitted because they failed or have no verified local file."; } catch (Exception) { Status.Text = "Could not save playlist. Check destination permissions."; }
    }
    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (operation != null) { e.Cancel = true; operation.Cancel(); Status.Text = "Cancelling. Close again after the operation stops."; }
        else if (watchTask is { IsCompleted: false }) { watchTimer?.Stop(); e.Cancel = true; CloseAfterWatchStops(); }
        else { watchTimer?.Stop(); CloseQueuePersistence(); try { SaveSettings(); } catch (Exception) { } }
    }
}
