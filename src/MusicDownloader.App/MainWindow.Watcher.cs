using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MusicDownloader.Core;

namespace MusicDownloader.App;

public partial class MainWindow
{
    private PlaylistWatcher? playlistWatcher;
    private DispatcherTimer? watchTimer;
    private CancellationTokenSource? watchCancellation;
    private Task? watchTask;
    private bool watchClosePending;

    private void InitializeWatcher()
    {
        playlistWatcher = new PlaylistWatcher(inbox);
        SelectByTag(WatchIntervalPicker, settings.WatchedPlaylistInterval.ToString());
        watchTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        watchTimer.Tick += async (_, _) => await StartWatchChecksAsync(manual: false);
        ApplyWatchSchedule();
    }

    private void WatchInterval_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (watchTimer == null || WatchIntervalPicker.SelectedItem is not ComboBoxItem { Tag: string tag } || !Enum.TryParse<WatchInterval>(tag, out var interval)) return;
        settings.WatchedPlaylistInterval = interval;
        ApplyWatchSchedule();
        try { storage.Save("settings.json", settings); }
        catch (Exception) { Status.Text = "Could not save the watch interval."; }
        if (interval == WatchInterval.Off) watchCancellation?.Cancel();
    }

    private void ApplyWatchSchedule()
    {
        if (settings.WatchedPlaylistInterval == WatchInterval.Off || !Enum.IsDefined(settings.WatchedPlaylistInterval)) watchTimer?.Stop();
        else watchTimer?.Start();
    }

    private async void CheckWatchedInbox_Click(object sender, RoutedEventArgs e) => await StartWatchChecksAsync(manual: true);

    private async Task StartWatchChecksAsync(bool manual)
    {
        if (watchClosePending || operation != null || watchTask is { IsCompleted: false })
        {
            if (manual) InboxNotice.Text = "A download or playlist check is already running. Try again when it finishes.";
            return;
        }
        if (!manual && settings.WatchedPlaylistInterval == WatchInterval.Off) return;
        if (queueStore?.CanSave != true)
        {
            if (manual) InboxNotice.Text = "Watched checks require this window to own the saved queue.";
            return;
        }
        try
        {
            if (manual) SaveSettings();
            var entries = inbox.Read().Where(entry => entry.IsWatched &&
                (manual || PlaylistWatcher.IsDue(entry, settings.WatchedPlaylistInterval, DateTimeOffset.UtcNow))).ToArray();
            if (entries.Length == 0)
            {
                if (manual) InboxNotice.Text = "Mark a playlist link with Watch / unwatch first.";
                return;
            }
            // Snapshot credentials and network settings in memory so an edit does not mutate a running engine.
            var snapshot = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
            var engine = new YtDlpEngine(snapshot, storage);
            var audio = SelectedAudio;
            var cancellation = new CancellationTokenSource();
            watchCancellation = cancellation;
            watchTask = RunWatchChecksAsync(entries, engine, snapshot, audio, manual, cancellation.Token);
            try { await watchTask; }
            finally
            {
                watchTask = null;
                watchCancellation = null;
                cancellation.Dispose();
            }
        }
        catch (OperationCanceledException) { if (manual && operation == null && !watchClosePending) InboxNotice.Text = "Watched check cancelled."; }
        catch (Exception) { if (operation == null) InboxNotice.Text = "Could not check watched playlists. Check the settings and source connection."; }
    }

    private async Task RunWatchChecksAsync(IReadOnlyList<InboxCapture> entries, YtDlpEngine engine, AppSettings snapshot,
        AudioSelection audio, bool manual, CancellationToken token)
    {
        if (playlistWatcher == null) return;
        int checkedCount = 0, added = 0, baselined = 0, baselineLists = 0, failed = 0;
        InboxNotice.Text = "Checking watched playlists…";
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[i];
            var result = await playlistWatcher.CheckAsync(entry, (url, ct) => engine.InspectSourceAsync(url, true, ct, strictWatchCheck: true),
                row => storage.IsArchived(row, audio), QueueWatchedRows, token);
            if (result.Succeeded)
            {
                checkedCount++; added += result.AddedCount; baselined += result.BaselineCount;
                if (!entry.WatchInitialized) baselineLists++;
            }
            else failed++;
            if (i + 1 < entries.Count)
            {
                var min = Math.Clamp(snapshot.SleepMinSeconds, 0, 60);
                var max = Math.Clamp(Math.Max(min, snapshot.SleepMaxSeconds), min, 120);
                if (max > 0) await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(min, max + 1)), token);
            }
        }
        var summary = $"Checked {checkedCount} playlist(s); queued {added} new track(s).";
        if (baselineLists > 0) summary += $" Initialized {baselineLists} playlist(s) with {baselined} existing tracks; use Preview for older tracks.";
        if (failed > 0) summary += $" {failed} failed; see Last check error.";
        RefreshInbox(summary);
        if (manual && added > 0) QueueTab.IsSelected = true;
        if (operation == null) Status.Text = summary;
    }

    private WatchQueueCommit QueueWatchedRows(IReadOnlyList<Track> rows)
    {
        if (queueStore?.CanSave != true) return new([], 0);
        var keys = tracks.Where(t => !string.IsNullOrEmpty(t.Id)).Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var added = 0;
        foreach (var row in rows)
        {
            if (!keys.Add(row.Key)) continue;
            row.Selected = false;
            tracks.Add(row);
            added++;
        }
        // Persist before the inbox marks keys seen. A crash between these writes can produce a
        // duplicate discovery attempt, but it cannot hide a track that never reached durable storage.
        if (!queueStore.Save(tracks)) return new([], 0);
        return new(rows.Select(r => r.Key).ToArray(), added);
    }

    private async Task StopWatchCheckAsync()
    {
        if (watchTask is not { IsCompleted: false } running) return;
        watchCancellation?.Cancel();
        try { await running; }
        catch (OperationCanceledException) { }
        catch (Exception) { }
    }

    private async void CloseAfterWatchStops()
    {
        if (watchClosePending) return;
        watchClosePending = true;
        Status.Text = "Stopping watched-playlist check…";
        await StopWatchCheckAsync();
        // Closing can be requested outside a dispatcher synchronization context.
        await Dispatcher.InvokeAsync(Close);
    }

    private void WatchTitleFilter_Click(object sender, RoutedEventArgs e)
    {
        if (InboxGrid.SelectedItem is not InboxCapture entry) { InboxNotice.Text = "Select a saved playlist first."; return; }
        var field = new TextBox { Text = entry.TitleFilter ?? "", MaxLength = 200, Width = (double)FindResource("DialogFieldWidth") };
        var hint = new TextBlock { Text = "Only new tracks with titles containing this text are queued. Leave empty to match everything.", TextWrapping = TextWrapping.Wrap,
            Width = (double)FindResource("DialogFieldWidth"), Style = (Style)FindResource("SecondaryText"), Margin = Gap("GapBottomSm") };
        var save = new Button { Content = "Save filter", IsDefault = true, Style = (Style)FindResource("PrimaryButton") };
        var buttons = DialogButtons();
        buttons.Children.Add(save); buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        var dialog = CreateDialog("Watched playlist title filter", new StackPanel { Margin = Gap("DialogInset"), Children = { hint, field, buttons } });
        dialog.Loaded += (_, _) => { field.Focus(); field.SelectAll(); };
        save.Click += (_, _) =>
        {
            try { if (inbox.SetTitleFilter(entry.RequestId, field.Text)) dialog.DialogResult = true; else hint.Text = "This playlist no longer exists."; }
            catch (Exception) { hint.Text = "Could not save the title filter."; }
        };
        if (dialog.ShowDialog() == true) RefreshInbox("Watched playlist filter saved.");
    }
}
