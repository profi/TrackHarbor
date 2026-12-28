using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MusicDownloader.Core;

namespace MusicDownloader.App;

public partial class MainWindow
{
    private HistoryStore? history;

    private void InitializeHistory()
    {
        history = new HistoryStore(storage);
        RefreshHistory();
    }

    private void RefreshHistory(string? notice = null)
    {
        if (history == null || HistoryGrid == null || HistoryNotice == null) return;
        try
        {
            var query = HistoryFilter?.Text;
            var rows = history.Read(query);
            HistoryGrid.ItemsSource = rows;
            HistoryNotice.Text = notice ?? (string.IsNullOrWhiteSpace(query)
                ? $"{rows.Count} download history items."
                : rows.Count == 0 ? "No history matches your search." : $"{rows.Count} matching history item(s).");
        }
        catch (Exception) { HistoryNotice.Text = "Could not read download history. The download archive is unchanged."; }
        UpdateHistoryActions();
    }

    private void HistoryFilter_Changed(object sender, TextChangedEventArgs e) => RefreshHistory();
    private void HistorySelection_Changed(object sender, SelectionChangedEventArgs e) => UpdateHistoryActions();
    private void HistorySelectAll_Click(object sender, RoutedEventArgs e) => HistoryGrid.SelectAll();
    private void HistorySelectNone_Click(object sender, RoutedEventArgs e) => HistoryGrid.UnselectAll();

    private HistoryEntry? HistoryActionRow(object sender) =>
        sender is MenuItem { Parent: ContextMenu { PlacementTarget: DataGridRow { Item: HistoryEntry clicked } } }
            ? clicked : HistoryGrid.SelectedItems.Count == 1 ? HistoryGrid.SelectedItem as HistoryEntry : null;

    private HistoryEntry[] HistoryActionRows(object sender)
    {
        if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: DataGridRow { Item: HistoryEntry clicked, IsSelected: false } } })
            return [clicked];
        return HistoryGrid.SelectedItems.Cast<HistoryEntry>().ToArray();
    }

    private void UpdateHistoryActions()
    {
        if (HistoryGrid == null || HistorySelectionCount == null) return;
        var selected = HistoryGrid.SelectedItems.Cast<HistoryEntry>().ToArray();
        var row = selected.Length == 1 ? selected[0] : null;
        HistoryOpenFile.IsEnabled = row?.FileExists == true;
        HistoryOpenFolder.IsEnabled = row?.FolderExists == true;
        HistoryCopyLink.IsEnabled = HistoryAddToQueue.IsEnabled = selected.Any(entry => entry.HasSourceLink);
        HistoryRemove.IsEnabled = HistorySelectNone.IsEnabled = selected.Length > 0;
        HistorySelectAll.IsEnabled = selected.Length < HistoryGrid.Items.Count;
        HistoryRedownload.IsEnabled = selected.Any(entry => entry.RedownloadOptions() != null);
        HistorySelectionCount.Text = $"{selected.Length} selected";
    }

    private void HistoryOpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryActionRow(sender) is { FileExists: true } row) Open(row.Path);
        else UpdateHistoryActions();
    }
    private void HistoryOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryActionRow(sender) is { FolderExists: true } row && Path.GetDirectoryName(row.Path) is { } folder) Open(folder);
        else UpdateHistoryActions();
    }
    private void HistoryCopyLink_Click(object sender, RoutedEventArgs e)
    {
        var urls = HistoryActionRows(sender).Where(row => row.HasSourceLink).Select(row => row.Url).Distinct().ToArray();
        if (urls.Length > 0)
        {
            try { Clipboard.SetText(string.Join(Environment.NewLine, urls)); HistoryNotice.Text = $"Copied {urls.Length} source link(s)."; }
            catch (Exception) { HistoryNotice.Text = "Could not copy the links."; }
        }
    }
    private void HistoryRemove_Click(object sender, RoutedEventArgs e)
    {
        var rows = HistoryActionRows(sender);
        if (history == null || rows.Length == 0) return;
        try
        {
            var removed = history.Remove(rows.Select(row => row.Id));
            RefreshHistory($"Removed {removed} history item(s).");
        }
        catch (Exception) { HistoryNotice.Text = "Could not remove the history items."; }
    }
    private void HistoryAddToQueue_Click(object sender, RoutedEventArgs e)
    {
        if (operation != null) { HistoryNotice.Text = "Wait for the current operation to finish."; return; }
        var rows = HistoryActionRows(sender).Where(row => row.HasSourceLink).ToArray();
        if (rows.Length == 0) return;

        foreach (var row in rows)
            QueueHistoryTrack(row);
        QueueTab.IsSelected = true;
        Status.Text = $"Added {rows.Length} history track(s) to the queue.";
    }

    private Track QueueHistoryTrack(HistoryEntry row)
    {
        var track = new Track { Url = row.Url, Title = row.Title, Group = row.Service, Clip = row.Audio?.Clip };
        tracks.Add(track);
        return track;
    }

    private async void HistoryRedownload_Click(object sender, RoutedEventArgs e)
    {
        if (operation != null) { HistoryNotice.Text = "Wait for the current operation to finish."; return; }
        var jobs = HistoryActionRows(sender)
            .Select(row => (Row: row, Options: row.RedownloadOptions()))
            .Where(job => job.Options != null)
            .ToArray();
        if (jobs.Length == 0) { UpdateHistoryActions(); return; }

        var existing = jobs.Where(job => job.Row.FileExists).ToArray();
        string? copyFolder = null;
        if (existing.Length > 0)
        {
            var folder = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a different folder for new copies", InitialDirectory = existing[0].Options!.Destination };
            if (folder.ShowDialog(this) != true) return;
            copyFolder = Path.TrimEndingDirectorySeparator(folder.FolderName);
            if (existing.Any(job => string.Equals(copyFolder, Path.TrimEndingDirectorySeparator(job.Options!.Destination), StringComparison.OrdinalIgnoreCase)))
            {
                HistoryNotice.Text = "Choose a folder different from the original download folders.";
                return;
            }
        }
        await Execute(async (engine, token) =>
        {
            var queue = new DownloadQueue(engine, history);
            var downloaded = 0;
            var attempted = 0;
            QueueTab.IsSelected = true;
            foreach (var job in jobs)
            {
                if (token.IsCancellationRequested) break;
                var options = job.Options!;
                if (copyFolder != null && job.Row.FileExists)
                    options = options with { Destination = copyFolder };
                var track = QueueHistoryTrack(job.Row);
                await queue.RunAsync([track], options, false, token);
                attempted++;
                if (track.State == "Completed") downloaded++;
                Status.Text = jobs.Length == 1 ? track.State + ": " + track.Detail : $"Downloaded {downloaded} of {attempted} attempted history tracks.";
            }
            RefreshHistory();
        });
    }
}
