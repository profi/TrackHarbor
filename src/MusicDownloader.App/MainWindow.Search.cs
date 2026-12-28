using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MusicDownloader.Core;

namespace MusicDownloader.App;

public partial class MainWindow
{
    private void ShowSearchResults(string query, SearchProvider provider, IReadOnlyList<Track> results)
    {
        var label = query.Length > 24 ? query[..24] + "…" : query;
        var tab = new TabItem
        {
            ToolTip = $"{provider} search for {query}",
            Content = results,
            ContentTemplate = (DataTemplate)FindResource("SearchResultsContent")
        };
        var close = new Button
        {
            Content = "×", ToolTip = "Close search results", Tag = tab,
            Style = (Style)FindResource("SubtleButton"), Width = 24, Height = 24,
            Padding = Gap("GapNone"), Margin = Gap("GapLeftSm")
        };
        AutomationProperties.SetName(close, $"Close search results for {query}");
        close.Click += SearchResultsClose_Click;
        var title = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        tab.Header = new StackPanel { Orientation = Orientation.Horizontal, Children = { title, close } };
        MainTabs.Items.Add(tab);
        MainTabs.SelectedItem = tab;
    }

    private void SearchResultsSelectAll_Click(object sender, RoutedEventArgs e) => SetSearchResultChecks(sender, true);
    private void SearchResultsSelectNone_Click(object sender, RoutedEventArgs e) => SetSearchResultChecks(sender, false);

    private static void SetSearchResultChecks(object sender, bool selected)
    {
        if (sender is not FrameworkElement { DataContext: IReadOnlyList<Track> results }) return;
        foreach (var result in results)
            result.Selected = selected && result.CanSetClip;
    }

    private static Track? ClickedSearchResult(object sender) =>
        sender is MenuItem { Parent: ContextMenu { PlacementTarget: DataGridRow { Item: Track { CanSetClip: true } row } } }
            ? row : null;

    private Track[] SelectedSearchResults(object sender)
    {
        IEnumerable<Track> results = sender switch
        {
            MenuItem when ClickedSearchResult(sender) is { } clicked => [clicked],
            Button { DataContext: IReadOnlyList<Track> rows } => rows.Where(row => row.Selected && row.CanSetClip),
            _ => []
        };
        var selected = results
            .Select(result => new Track
            {
                Url = result.Url, Id = result.Id, Extractor = result.Extractor, Title = result.Title,
                Group = result.Group, DurationSeconds = result.DurationSeconds, ThumbnailUrl = result.ThumbnailUrl,
                State = result.State, Detail = result.Detail, Clip = result.Clip
            })
            .ToArray();
        if (selected.Length == 0) Status.Text = "Check at least one track in the search results.";
        return selected;
    }

    private void QueueSearchResults(IEnumerable<Track> selected, AudioSelection audio)
    {
        foreach (var track in selected)
        {
            MarkArchived(track, track.ApplyClip(audio));
            tracks.Add(track);
        }
        QueueTab.IsSelected = true;
        QueueFilterBox.Clear();
        FailedOnlyCheck.IsChecked = false;
    }

    private void SearchResultsQueue_Click(object sender, RoutedEventArgs e)
    {
        if (operation != null) return;
        var selected = SelectedSearchResults(sender);
        if (selected.Length == 0) return;
        QueueSearchResults(selected, SelectedAudio);
        TracksGrid.ScrollIntoView(selected[0]);
        Status.Text = $"Added {selected.Length} search result(s) to the queue.";
    }

    private async void SearchResultsDownload_Click(object sender, RoutedEventArgs e)
    {
        if (operation != null) return;
        var selected = SelectedSearchResults(sender);
        if (selected.Length == 0) return;
        await Execute(async (engine, token) =>
        {
            var audio = SelectedAudio with { Clip = selected.Any(track => track.Clip == null) ? ReadDefaultClip() : null };
            if (Filename.Text.Trim().Length > 0 && selected.Length != 1)
                throw new System.InvalidOperationException("An optional filename requires exactly one selected track.");
            QueueSearchResults(selected, audio);
            await Download(engine, token, false, selected, audio);
        });
    }

    private void SearchResultsClose_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TabItem tab }) return;
        if (tab.IsSelected) QueueTab.IsSelected = true;
        MainTabs.Items.Remove(tab);
        e.Handled = true;
    }

    private void SearchResultCopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (ClickedSearchResult(sender) is not { } track) return;
        try { Clipboard.SetText(track.Url); Status.Text = "Source link copied."; }
        catch (System.Runtime.InteropServices.ExternalException) { Status.Text = "The clipboard is busy. Try copying again."; }
    }
}
