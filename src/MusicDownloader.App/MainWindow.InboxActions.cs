using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using MusicDownloader.Core;

namespace MusicDownloader.App;

public partial class MainWindow
{
    private enum InputAction { Queue, Preview, Download }

    private Task ProcessPaste(InputAction action) => Execute(async (engine, token) =>
    {
        var scan = ReadLinks();
        await ProcessLinks(engine, token, scan.Sources, action);
        KeepUnusedLines(scan.LinesWithoutLinks);
        if (scan.LinesWithoutLinks.Count > 0)
            Status.Text += $" Unprocessed lines remain in the paste box ({scan.LinesWithoutLinks.Count}).";
    });

    private async void DownloadInbox_Click(object sender, RoutedEventArgs e) => await ProcessInbox(InputAction.Download);
    private async void PreviewInbox_Click(object sender, RoutedEventArgs e) => await ProcessInbox(InputAction.Preview);

    private void ToggleWatchInbox_Click(object sender, RoutedEventArgs e)
    {
        if (InboxGrid.SelectedItem is not InboxCapture entry)
        {
            InboxNotice.Text = "Select a saved link to watch or unwatch.";
            return;
        }
        try
        {
            var next = !entry.IsWatched;
            inbox.SetWatched(entry.RequestId, next);
            RefreshInbox(next ? "Playlist marked as watched." : "Removed from watched playlists.");
        }
        catch (SqliteException)
        {
            InboxNotice.Text = "Could not update the watch setting. Try again.";
        }
    }

    private Task ProcessInbox(InputAction action)
    {
        if (InboxGrid.SelectedItem is InboxCapture capture)
            return Execute((engine, token) => ProcessLinks(engine, token, [new SourceLink(capture.Url)], action, fromInbox: true));
        InboxNotice.Text = "Select a saved link.";
        return Task.CompletedTask;
    }

    private async Task ProcessLinks(YtDlpEngine engine, CancellationToken token, IReadOnlyList<SourceLink> sources,
        InputAction action, bool fromInbox = false)
    {
        var directDownloads = new List<Track>();
        var audio = action == InputAction.Download ? default : SelectedAudio;
        var previewedCollection = false;
        Track? failed = null;
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            var url = source.Url;
            if (!InboxStore.IsSourceUrl(url))
            {
                failed = AddPreviewFailure(source, "Enter an HTTP or HTTPS source URL.");
                continue;
            }

            bool? scope = HasYouTubePlaylistAndTrack(new Uri(url)) ? ChoosePlaylistScope() : null;
            if (action == InputAction.Queue && scope != true)
            {
                tracks.Add(new Track { Url = url, Title = "Resolving source title…", Clip = source.Clip });
                continue;
            }

            Status.Text = "Resolving source…";
            try
            {
                var preview = await engine.InspectSourceAsync(url, scope ?? true, token);
                var isCollection = preview.IsCollection || scope == true;
                if (preview.Tracks.Count == 0)
                {
                    failed = AddPreviewFailure(source, "This collection returned no tracks.");
                    continue;
                }

                foreach (var stale in tracks.Where(row => row.Url == url && row.Clip == source.Clip && row.RequiresPreview).ToArray())
                    tracks.Remove(stale);
                previewedCollection |= isCollection;
                foreach (var row in preview.Tracks)
                {
                    if (isCollection) row.Selected = false;
                    row.Clip = source.Clip;
                    MarkArchived(row, row.ApplyClip(isCollection ? SelectedAudio : audio));
                    tracks.Add(row);
                    if (!isCollection) directDownloads.Add(row);
                }
            }
            catch (InvalidOperationException ex)
            {
                failed = AddPreviewFailure(source, ex.Message);
            }
            catch (System.Text.Json.JsonException)
            {
                failed = AddPreviewFailure(source, "Could not read the source preview. Try again or edit the link.");
            }
        }

        if (fromInbox && failed != null)
        {
            InboxNotice.Text = failed.Detail + " Retry preview or edit this link.";
            Status.Text = failed.Detail;
            return;
        }

        QueueTab.IsSelected = true;
        if (action == InputAction.Download && directDownloads.Count != 0)
            await Download(engine, token, false, directDownloads, audio);
        if (previewedCollection)
            Status.Text = "Collection ready. Select the tracks you want, then click Download selected.";
        else if (action != InputAction.Download || directDownloads.Count == 0)
            Status.Text = failed?.Detail ?? "Links are ready in the download queue.";
    }

    private Track AddPreviewFailure(SourceLink source, string detail)
    {
        var existing = tracks.FirstOrDefault(row => row.Url == source.Url && row.Clip == source.Clip && row.RequiresPreview);
        if (existing != null)
        {
            existing.Detail = detail;
            return existing;
        }
        var row = new Track { Url = source.Url, Clip = source.Clip, Title = "Preview failed", State = "Failed", Detail = detail, RequiresPreview = true };
        tracks.Add(row);
        return row;
    }

    private void MarkArchived(Track row, AudioSelection audio)
    {
        if (row.IsCollection || row.State != "Ready" || !storage.IsArchived(row, audio)) return;
        var path = storage.Locate(row, audio);
        row.Detail = path == null ? "Already downloaded; the local file is missing." : "Already downloaded";
        if (!settings.UseArchive) return;
        row.LastAudioSelection = audio;
        if (path == null)
        {
            row.State = "Missing file";
            return;
        }
        row.State = "Skipped";
        row.LocalPath = path;
        row.Progress = 100;
    }

    private static bool HasYouTubePlaylistAndTrack(Uri uri)
    {
        var shortLink = uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase);
        var youtube = uri.Host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase);
        return (youtube || shortLink) && HasQueryValue(uri, "list")
            && (HasQueryValue(uri, "v") || (shortLink && uri.AbsolutePath.Length > 1));
    }

    private static bool HasQueryValue(Uri uri, string key) =>
        uri.Query.TrimStart('?').Split('&').Any(part =>
            part.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase) && part.Length > key.Length + 1);

    private bool ChoosePlaylistScope()
    {
        var choice = false;
        var buttons = DialogButtons();
        var subject = new TextBlock { Text = "This YouTube link includes a track and a playlist." };
        var content = new StackPanel { Margin = Gap("DialogInset"), Children = { subject, buttons } };
        var dialog = CreateDialog("Choose what to open", content);
        var track = new Button { Content = "This track", IsDefault = true, Style = (Style)FindResource("PrimaryButton") };
        track.Click += (_, _) => dialog.DialogResult = true;
        var playlist = new Button { Content = "Entire playlist" };
        playlist.Click += (_, _) => { choice = true; dialog.DialogResult = true; };
        buttons.Children.Add(track);
        buttons.Children.Add(playlist);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Margin = Gap("GapNone") });
        if (dialog.ShowDialog() != true) throw new OperationCanceledException();
        return choice;
    }

    private void EditInboxLink_Click(object sender, RoutedEventArgs e)
    {
        if (InboxGrid.SelectedItem is not InboxCapture entry)
        {
            InboxNotice.Text = "Select a saved link to edit.";
            return;
        }

        var url = new TextBox { Text = entry.Url, Width = (double)FindResource("DialogFieldWidth") };
        var notice = new TextBlock { Margin = Gap("GapTopSm"), Style = (Style)FindResource("SecondaryText") };
        AutomationProperties.SetName(url, "Link");
        AutomationProperties.SetLiveSetting(notice, AutomationLiveSetting.Assertive);
        var save = new Button { Content = "Save link", IsDefault = true, Style = (Style)FindResource("PrimaryButton") };
        var buttons = DialogButtons();
        buttons.Children.Add(save);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Margin = Gap("GapNone") });
        var content = new StackPanel { Margin = Gap("DialogInset"), Children = { url, notice, buttons } };
        var dialog = CreateDialog("Edit inbox link", content);
        dialog.Loaded += (_, _) => { url.Focus(); url.SelectAll(); };
        save.Click += (_, _) =>
        {
            var updated = url.Text.Trim();
            if (!InboxStore.IsSourceUrl(updated))
            {
                notice.Text = "Enter a valid HTTP or HTTPS link.";
                return;
            }

            try
            {
                if (updated != entry.Url && !inbox.EditUrl(entry.RequestId, updated))
                {
                    notice.Text = "This URL is already in the inbox, or the link was removed.";
                    return;
                }
                foreach (var stale in tracks.Where(row => row.Url == entry.Url && row.RequiresPreview).ToArray())
                    tracks.Remove(stale);
                dialog.DialogResult = true;
            }
            catch (SqliteException)
            {
                notice.Text = "Could not save the edit. Try again.";
            }
        };
        if (dialog.ShowDialog() == true) RefreshInbox("Saved link. You can retry the preview.");
    }

    private Thickness Gap(string key) => (Thickness)FindResource(key);

    private StackPanel DialogButtons() => new()
    {
        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = Gap("GapTopLg")
    };

    private Window CreateDialog(string title, object content)
    {
        var dialog = new Window
        {
            Owner = this, Title = title, Content = content, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        ThemeManager.Attach(dialog);
        return dialog;
    }
}
