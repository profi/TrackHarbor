using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MusicDownloader.Core;

namespace MusicDownloader.App;

public partial class MainWindow
{
    private ClipRange? ReadDefaultClip()
    {
        try { return ClipRange.FromText(ClipStart.Text, ClipEnd.Text); }
        catch (ArgumentException ex) { throw new InvalidOperationException(ex.Message, ex); }
    }

    private void EditTrackClip_Click(object sender, RoutedEventArgs e)
    {
        var track = sender switch
        {
            Button { DataContext: Track row } => row,
            MenuItem { Parent: ContextMenu { PlacementTarget: DataGridRow { Item: Track row } } } => row,
            _ => null
        };
        if (operation != null || track is not { CanSetClip: true }) return;

        var start = new TextBox { Text = track.Clip is { } clip ? ClipRange.FormatTime(clip.StartMs) : "" };
        var end = new TextBox { Text = track.Clip?.EndMs is { } endMs ? ClipRange.FormatTime(endMs) : "" };
        Ui.SetPlaceholder(start, "0:00");
        Ui.SetPlaceholder(end, "End of track");
        var notice = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = (Style)FindResource("SecondaryText"), Margin = Gap("GapTopSm") };
        AutomationProperties.SetLiveSetting(notice, AutomationLiveSetting.Assertive);
        var buttons = DialogButtons();
        var save = new Button { Content = "Save range", IsDefault = true, Style = (Style)FindResource("PrimaryButton") };
        buttons.Children.Add(save);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Margin = Gap("GapNone") });
        var content = new StackPanel
        {
            Margin = Gap("DialogInset"),
            Width = (double)FindResource("DialogFieldWidth"),
            Children =
            {
                new TextBlock { Text = track.Title, TextTrimming = TextTrimming.CharacterEllipsis },
                new Label { Content = "_Start", Target = start, Margin = Gap("GapTopSm") }, start,
                new Label { Content = "_End", Target = end, Margin = Gap("GapTopSm") }, end,
                new TextBlock { Text = "Use seconds or a time like 1:05. Clear both fields to use the queue default.",
                    TextWrapping = TextWrapping.Wrap, Margin = Gap("GapTopSm"), Style = (Style)FindResource("SecondaryText") },
                notice, buttons
            }
        };
        var dialog = CreateDialog("Set clip range", content);
        dialog.Loaded += (_, _) => { start.Focus(); start.SelectAll(); };
        save.Click += (_, _) =>
        {
            try
            {
                track.Clip = ClipRange.FromText(start.Text, end.Text);
                dialog.DialogResult = true;
            }
            catch (ArgumentException ex) { notice.Text = ex.Message; }
        };
        dialog.ShowDialog();
    }
}
