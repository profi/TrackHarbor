using System;
using System.IO;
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
            var rows = history.Read(HistoryFilter?.Text);
            HistoryGrid.ItemsSource = rows;
            HistoryNotice.Text = notice ?? $"{rows.Count} download history items. Removing history never deletes files.";
        }
        catch (Exception) { HistoryNotice.Text = "Could not read download history. The download archive is unchanged."; }
        UpdateHistoryActions();
    }

    private void HistoryFilter_Changed(object sender, TextChangedEventArgs e) => RefreshHistory();
    private void HistorySelection_Changed(object sender, SelectionChangedEventArgs e) => UpdateHistoryActions();

    private void UpdateHistoryActions()
    {
        if (HistoryGrid == null || HistoryOpenFile == null || HistoryOpenFolder == null || HistoryCopyLink == null || HistoryRemove == null || HistoryRedownload == null) return;
        var row = HistoryGrid.SelectedItem as HistoryEntry;
        HistoryOpenFile.IsEnabled = row?.FileExists == true;
        HistoryOpenFolder.IsEnabled = row != null && Directory.Exists(Path.GetDirectoryName(row.Path));
        HistoryCopyLink.IsEnabled = row != null && InboxStore.IsSourceUrl(row.Url);
        HistoryRemove.IsEnabled = row != null;
        HistoryRedownload.IsEnabled = row?.RedownloadOptions() != null;
    }

    private void HistoryOpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is HistoryEntry { FileExists: true } row) Open(row.Path);
        else UpdateHistoryActions();
    }
    private void HistoryOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is HistoryEntry row && Path.GetDirectoryName(row.Path) is { } folder && Directory.Exists(folder)) Open(folder);
        else UpdateHistoryActions();
    }
    private void HistoryCopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is HistoryEntry row && InboxStore.IsSourceUrl(row.Url))
        {
            try { Clipboard.SetText(row.Url); HistoryNotice.Text = "Source link copied."; }
            catch (Exception) { HistoryNotice.Text = "Could not copy the link."; }
        }
    }
    private void HistoryRemove_Click(object sender, RoutedEventArgs e)
    {
        if (history == null || HistoryGrid.SelectedItem is not HistoryEntry row) return;
        try { history.Remove(row.Id); RefreshHistory("Removed from history. The file and archive are unchanged."); }
        catch (Exception) { HistoryNotice.Text = "Could not remove the history entry."; }
    }
    private async void HistoryRedownload_Click(object sender, RoutedEventArgs e)
    {
        if (operation != null) { HistoryNotice.Text = "Wait for the current operation to finish."; return; }
        if (HistoryGrid.SelectedItem is not HistoryEntry row || row.RedownloadOptions() is not { } options)
        { UpdateHistoryActions(); return; }
        await Execute(async (engine, token) =>
        {
            var track = new Track { Url = row.Url, Title = row.Title, Group = row.Service };
            tracks.Add(track);
            QueueTab.IsSelected = true;
            await new DownloadQueue(engine, history).RunAsync([track], options, false, token);
            Status.Text = track.State + ": " + track.Detail;
            RefreshHistory();
        });
    }
}
