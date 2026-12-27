using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using MusicDownloader.Core;

namespace MusicDownloader.App;

public partial class MainWindow
{
    private QueueStore? queueStore;
    private DispatcherTimer? queueSaveTimer;
    private readonly HashSet<Track> observedQueueRows = [];
    private bool queuePersistenceClosed;

    private void InitializeQueuePersistence()
    {
        queueStore = new QueueStore(storage);
        var restored = queueStore.Restore();
        foreach (var track in restored.Tracks) tracks.Add(track);
        ShowQueuePersistenceNotice(restored.Notice);
        SynchronizeQueueObservers();
        tracks.CollectionChanged += QueueRowsChanged;
        if (!queueStore.CanSave) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        queueSaveTimer = timer;
        timer.Tick += (_, _) => { timer.Stop(); SaveQueueSnapshot(); };
    }

    private void QueueRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        SynchronizeQueueObservers();
        ScheduleQueueSave();
    }

    private void SynchronizeQueueObservers()
    {
        var current = tracks.ToHashSet();
        foreach (var track in observedQueueRows.Where(t => !current.Contains(t)).ToArray())
        {
            track.PropertyChanged -= QueueRowChanged;
            observedQueueRows.Remove(track);
        }
        foreach (var track in current)
            if (observedQueueRows.Add(track)) track.PropertyChanged += QueueRowChanged;
    }

    private void QueueRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Track.Progress)) return;
        // Concurrent jobs raise events on worker threads; only the UI thread can snapshot the collection.
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => HandleQueueRowChange(e.PropertyName)), DispatcherPriority.Background);
            return;
        }
        HandleQueueRowChange(e.PropertyName);
    }

    private void HandleQueueRowChange(string? property)
    {
        if (queuePersistenceClosed) return;
        if (property == nameof(Track.Selected)) UpdateQueueCount();
        if ((FailedOnlyCheck?.IsChecked == true || !string.IsNullOrWhiteSpace(QueueFilterBox?.Text)) &&
            property is nameof(Track.State) or nameof(Track.Title) or nameof(Track.Detail)) RefreshQueueFilter();
        ScheduleQueueSave();
    }

    private void ScheduleQueueSave()
    {
        if (queuePersistenceClosed || queueSaveTimer == null) return;
        // Coalesce bursts, but do not keep pushing the deadline back while a job is running.
        if (!queueSaveTimer.IsEnabled) queueSaveTimer.Start();
    }

    private void SaveQueueSnapshot()
    {
        if (queueStore is { CanSave: true } && !queueStore.Save(tracks))
            ShowQueuePersistenceNotice("Could not save the queue. Changes will be retried on the next update or close.");
    }

    private void ShowQueuePersistenceNotice(string? text)
    {
        QueuePersistenceNotice.Text = text ?? "";
        QueuePersistenceNotice.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void CloseQueuePersistence()
    {
        queuePersistenceClosed = true;
        queueSaveTimer?.Stop();
        SaveQueueSnapshot();
        tracks.CollectionChanged -= QueueRowsChanged;
        foreach (var track in observedQueueRows) track.PropertyChanged -= QueueRowChanged;
        observedQueueRows.Clear();
        queueStore?.Dispose();
    }
}
