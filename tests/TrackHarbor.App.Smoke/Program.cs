using System.IO;
using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using MusicDownloader.App;
using MusicDownloader.Core;
using DragDeltaEventArgs = System.Windows.Controls.Primitives.DragDeltaEventArgs;
using Thumb = System.Windows.Controls.Primitives.Thumb;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--watch-test"]) return WatchTest();
        if (args is ["--large-queue-test"]) return LargeQueueTest();
        if (args is ["--tool-detection-test"]) return ToolDetectionTest();
        if (args is ["--local-clip-acceptance"]) return ClipAcceptance(live: false);
        if (args is ["--authorized-clip-acceptance"]) return ClipAcceptance(live: true);
        if (args.Length != 0) return CrashTest(args);
        var root = Environment.GetEnvironmentVariable("TRACKHARBOR_DATA_ROOT");
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root) ||
            Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            throw new InvalidOperationException("Set TRACKHARBOR_DATA_ROOT to a new, empty test directory.");
        Directory.CreateDirectory(root);
        var storage = new Storage(root);
        var settings = new AppSettings
        {
            Destination = Path.Combine(root, "downloads"),
            MixxxDestination = Path.Combine(root, "mixxx")
        };
        PresetLibrary.EnsureBuiltIns(settings);
        var customValues = new PresetValues(Path.Combine(root, "custom"), MediaMode.Video, AudioFormat.M4a,
            AudioQuality.Kbps192, VideoContainer.Mkv, VideoResolution.P720, true, -16, 3, false,
            OutputTemplatePreset.ArtistDashTitle, "%(title)s.%(ext)s");
        var custom = PresetLibrary.Add(settings, "Custom test preset", customValues);
        settings.SelectedPresetId = DownloadPreset.DownloadsId;
        storage.Save("settings.json", settings);
        using (var queue = new QueueStore(storage))
        {
            Check(queue.Save([
                new Track { Url = "https://example.invalid/a", Title = "Alpha", Id = "a", Extractor = "generic", Selected = false, State = "Downloading", DurationSeconds = 120 },
                new Track { Url = "https://example.invalid/b", Title = "Bravo", Id = "b", Extractor = "generic", Selected = true, State = "Failed", DurationSeconds = 20 },
                new Track { Url = "https://example.invalid/c", Title = "Charlie", Id = "c", Extractor = "generic", Selected = true, State = "Completed", LocalPath = Path.Combine(root, "missing.mp3") }
            ]), "fixture saved");
        }

        var existingFile = Path.Combine(root, "existing.mp3");
        var missingFile = Path.Combine(root, "missing-history.mp3");
        File.WriteAllText(existingFile, "history fixture");
        File.WriteAllText(missingFile, "history fixture");
        var historyStore = new HistoryStore(storage);
        var options = new DownloadOptions(root, null, true);
        historyStore.RecordCompleted(new Track { Url = "https://example.invalid/history-one", Title = "Existing record" }, options, new("Completed", "", existingFile), DateTimeOffset.UtcNow);
        historyStore.RecordCompleted(new Track { Url = "https://example.invalid/history-two", Title = "Missing record" }, options, new("Completed", "", missingFile), DateTimeOffset.UtcNow);
        File.Delete(missingFile);
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var window = new MainWindow();
        var grid = Control<DataGrid>(window, "TracksGrid");
        var rows = grid.ItemsSource.Cast<Track>().ToArray();
        Check(rows.Length == 3 && rows[0].Title == "Alpha" && rows[1].Title == "Bravo", "queue restored in order");
        Check(rows[0].State == "Ready" && !rows[0].Selected, "interrupted row recovered without auto-start");
        Check(rows[2].State == "Missing file", "missing output shown");
        Check(rows[0].LengthDisplay == "2:00", "duration displayed");
        var failedOnly = Control<CheckBox>(window, "FailedOnlyCheck");
        var filter = Control<TextBox>(window, "QueueFilterBox");
        failedOnly.IsChecked = true;
        var view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
        Check(view.Cast<Track>().Single().Title == "Bravo", "failed-only filter");
        filter.Text = "Alpha";
        Check(view.IsEmpty, "text and failed filter combine");
        filter.Text = "";
        failedOnly.IsChecked = false;
        Check(view.Cast<Track>().Count() == 3, "clear filter restores rows");
        Check(Control<TextBlock>(window, "AppVersionText").Text == "TrackHarbor v0.5.0-beta.1", "beta version shown");
        var presets = Control<ComboBox>(window, "Preset");
        Check(presets.Items.Count >= 2, "built-in presets loaded");
        presets.SelectedIndex = 1;
        Check(Control<TextBox>(window, "Destination").Text == Path.Combine(root, "mixxx"), "Mixxx preset applies saved folder");
        presets.SelectedIndex = 0;
        Check(Control<TextBox>(window, "Destination").Text == Path.Combine(root, "downloads"), "Downloads preset applies saved folder");
        presets.SelectedItem = presets.Items.Cast<DownloadPreset>().Single(p => p.Id == custom.Id);
        CheckCustomPreset(window, storage, custom);
        Control<RadioButton>(window, "DarkThemeButton").IsChecked = true;
        Check(storage.Read<AppSettings>("settings.json")?.ThemeMode == MusicDownloader.Core.ThemeMode.Dark, "dark theme applies and persists");
        Control<RadioButton>(window, "LightThemeButton").IsChecked = true;
        Check(Control<TabItem>(window, "HistoryTab") != null, "history tab instantiated");
        var historyGrid = Control<DataGrid>(window, "HistoryGrid");
        var historyFilter = Control<TextBox>(window, "HistoryFilter");
        historyFilter.Text = "Missing";
        var missingHistory = historyGrid.ItemsSource.Cast<HistoryEntry>().Single();
        historyGrid.SelectedItem = missingHistory;
        Check(Control<Button>(window, "HistoryRedownload").IsEnabled, "missing history row enables one-job retry");
        Check(!Control<Button>(window, "HistoryOpenFile").IsEnabled, "missing file cannot open");
        historyFilter.Text = "Existing";
        var existingHistory = historyGrid.ItemsSource.Cast<HistoryEntry>().Single();
        historyGrid.SelectedItem = existingHistory;
        Check(Control<Button>(window, "HistoryOpenFile").IsEnabled, "existing history file can open");
        Control<Button>(window, "HistoryRemove").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(File.Exists(existingFile) && historyStore.Read("Existing").Count == 0, "history removal leaves file intact");
        Check(Control<ComboBox>(window, "WatchIntervalPicker").SelectedItem is ComboBoxItem { Tag: "Off" }, "watch schedule defaults off");
        rows[0].Selected = true;
        window.Close();
        using (var queue = new QueueStore(storage))
        {
            Check(queue.CanSave, "queue lock released on close");
            var restored = queue.Restore().Tracks;
            Check(restored.Count == 3 && restored[0].Selected && restored[0].State == "Ready", "close flush persisted changed selection");
        }
        var inbox = new InboxStore(Path.Combine(root, "inbox.db"));
        var keptLink = new InboxCapture(Guid.NewGuid(), "https://example.invalid/keep", DateTimeOffset.UtcNow);
        var removedLink = new InboxCapture(Guid.NewGuid(), "https://example.invalid/remove", DateTimeOffset.UtcNow);
        inbox.Save([keptLink, removedLink]);
        var reopened = new MainWindow();
        CheckCustomPreset(reopened, storage, custom);
        Check(Control<ComboBox>(reopened, "Preset").Items.Cast<DownloadPreset>().Single(p => p.Id == DownloadPreset.DownloadsId).Values.Destination == Path.Combine(root, "downloads") &&
              Control<ComboBox>(reopened, "Preset").Items.Cast<DownloadPreset>().Single(p => p.Id == DownloadPreset.MixxxId).Values.Destination == Path.Combine(root, "mixxx"), "both original preset folders survive reopening");
        reopened.Show();
        var reopenedGrid = Control<DataGrid>(reopened, "TracksGrid");
        PumpUntil(() => reopened.IsLoaded && reopenedGrid.IsEnabled, TimeSpan.FromSeconds(45));
        Check(reopenedGrid.IsEnabled, "startup tool detection leaves the queue enabled");
        var links = Control<TextBox>(reopened, "Links");
        var resizeGrip = Control<Thumb>(reopened, "LinksResizeGrip");
        Check(links.ActualHeight == 120, "paste box starts at the taller default");
        resizeGrip.RaiseEvent(new DragDeltaEventArgs(0, 40) { RoutedEvent = Thumb.DragDeltaEvent });
        reopened.UpdateLayout();
        Check(links.ActualHeight == 160, "dragging the paste box grip increases its height");
        resizeGrip.RaiseEvent(new DragDeltaEventArgs(0, 1000) { RoutedEvent = Thumb.DragDeltaEvent });
        reopened.Height = reopened.MinHeight;
        reopened.UpdateLayout();
        Check(links.ActualHeight <= Math.Ceiling(links.MaxHeight) && reopenedGrid.ActualHeight >= 50,
            "paste box expansion leaves room for the queue at minimum window height");
        resizeGrip.RaiseEvent(new DragDeltaEventArgs(0, -1000) { RoutedEvent = Thumb.DragDeltaEvent });
        reopened.UpdateLayout();
        Check(links.ActualHeight == links.MinHeight, "dragging upward stops at the minimum paste box height");
        reopened.Height = (double)reopened.FindResource("WindowHeight");
        reopened.UpdateLayout();
        var reopenedRows = reopenedGrid.Items.Cast<Track>().ToArray();
        reopenedRows[2].Selected = false;
        var reopenedFilter = Control<TextBox>(reopened, "QueueFilterBox");
        var clearSelected = Control<Button>(reopened, "ClearSelectedButton");
        reopenedFilter.Text = "Charlie";
        Check(!clearSelected.IsEnabled, "hidden checks do not enable Clear selected");
        reopenedFilter.Text = "Bravo";
        Check(clearSelected.IsEnabled, "visible checked row enables Clear selected");
        clearSelected.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!clearSelected.IsEnabled, "Clear selected disables when the last visible checked row is removed");
        reopenedFilter.Clear();
        Check(reopenedGrid.Items.Cast<Track>().SequenceEqual([reopenedRows[0], reopenedRows[2]]), "Clear selected removes only the visible checked row");
        reopenedGrid.SelectedItem = reopenedRows[0];
        ClickRowMenu(reopenedGrid, reopenedRows[2], "Remove from queue");
        Check(reopenedGrid.Items.Cast<Track>().Single() == reopenedRows[0], "queue context menu removes the clicked row");

        reopened.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var editor = app.Windows.OfType<Window>().Single(window => window.Title == "Set clip range");
            var fields = ((StackPanel)editor.Content).Children.OfType<TextBox>().ToArray();
            fields[0].Text = "0:15";
            fields[1].Text = "0:30";
            Descendants<Button>(editor).Single(button => Equals(button.Content, "Save range"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        ClickRowMenu(reopenedGrid, reopenedRows[0], "Set clip range…");
        Check(reopenedRows[0].ClipDisplay == "0:15–0:30", "editing a track shows its own clip range");

        links.Text = @"https://example.invalid/clip\0:20\0:40";
        Check(Control<TextBlock>(reopened, "LinkSummary").Text.Contains("1 clip"), "pasted range is recognized in the paste box");
        links.Clear();

        Control<TabItem>(reopened, "InboxTab").IsSelected = true;
        var inboxGrid = Control<DataGrid>(reopened, "InboxGrid");
        var inboxRows = inboxGrid.Items.Cast<InboxCapture>().ToArray();
        inboxGrid.SelectedItem = inboxRows.Single(link => link.RequestId == keptLink.RequestId);
        ClickRowMenu(inboxGrid, inboxRows.Single(link => link.RequestId == removedLink.RequestId), "Remove link");
        Check(inbox.Read().Single().RequestId == keptLink.RequestId, "Inbox context menu removes the clicked saved link");
        reopened.Close();
        using (var queue = new QueueStore(storage))
        {
            var remaining = queue.Restore().Tracks.Single();
            Check(remaining.Id == "a", "queue removals persist on close");
            Check(remaining.Clip == ClipRange.Create(15000, 30000), "edited clip range persists on close");
        }
        app.Shutdown();
        Console.WriteLine("WPF isolated smoke checks passed. No real user data or external media accessed.");
        return 0;
    }

    private static void ClickRowMenu(DataGrid grid, object item, string header)
    {
        grid.ScrollIntoView(item);
        grid.UpdateLayout();
        PumpUntil(() => grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow, TimeSpan.FromSeconds(2));
        var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(item);
        var menu = row.ContextMenu;
        menu.PlacementTarget = row;
        menu.IsOpen = true;
        var command = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, header));
        Check(command.IsEnabled, $"row menu enables {header}");
        command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.IsOpen = false;
    }

    private static void CheckCustomPreset(Window window, Storage storage, DownloadPreset custom)
    {
        var values = custom.Values;
        string? Tag(string name) => (Control<ComboBox>(window, name).SelectedItem as ComboBoxItem)?.Tag as string;
        Check(Control<ComboBox>(window, "Preset").SelectedItem is DownloadPreset selected && selected.Id == custom.Id, "custom preset selected");
        Check(Control<TextBox>(window, "Destination").Text == values.Destination &&
            Tag("MediaModePicker") == values.MediaMode.ToString() && Tag("AudioFormatPicker") == values.Format.ToString() &&
            Tag("AudioQualityPicker") == values.Quality.ToString() && Tag("VideoContainerPicker") == values.Container.ToString() &&
            Tag("VideoResolutionPicker") == values.Resolution.ToString(), "custom preset applies destination and media controls");
        Check(Control<CheckBox>(window, "NormalizeLoudnessCheck").IsChecked == values.NormalizeLoudness &&
            Control<TextBox>(window, "TargetLufsBox").Text == "-16" && Control<TextBox>(window, "FadeOutBox").Text == "3" &&
            Control<CheckBox>(window, "EmbedArtCheck").IsChecked == values.EmbedCoverArt &&
            Tag("OutputTemplatePicker") == values.OutputTemplate.ToString() &&
            Control<TextBox>(window, "CustomTemplateBox").Text == values.CustomOutputTemplate, "custom preset applies processing and file naming controls");
        Check(PresetValues.Capture(storage.Read<AppSettings>("settings.json")!) == values &&
            Control<TextBlock>(window, "PresetStateText").Visibility == Visibility.Collapsed, "custom preset persists all settings without false modified indicator");
    }

    private static T Control<T>(Window window, string name) where T : class =>
        window.FindName(name) as T ?? throw new InvalidOperationException("Missing control: " + name);
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("Smoke check failed: " + description);
        Console.WriteLine("PASS: " + description);
    }
}
