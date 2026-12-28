using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Threading;
using MusicDownloader.App;
using MusicDownloader.Core;

internal static partial class Program
{
    private static int WatchTest()
    {
        var root = Environment.GetEnvironmentVariable("TRACKHARBOR_DATA_ROOT");
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root) ||
            Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            throw new InvalidOperationException("Set TRACKHARBOR_DATA_ROOT to a new, empty test directory.");
        var enginePath = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_YTDLP");
        var ffmpeg = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_FFMPEG");
        if (!File.Exists(enginePath) || !Directory.Exists(ffmpeg)) throw new InvalidOperationException("Set existing tool paths.");
        var storage = new Storage(root);
        storage.Save("settings.json", new AppSettings { EnginePath = enginePath!, FfmpegPath = ffmpeg!, Destination = Path.Combine(root, "downloads"), WatchedPlaylistInterval = WatchInterval.Hourly });
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var accepted = listener.AcceptTcpClientAsync(timeout.Token).AsTask();
        var inbox = new InboxStore(Path.Combine(root, "inbox.db"));
        var capture = new InboxCapture(Guid.NewGuid(), $"http://127.0.0.1:{port}/stall", DateTimeOffset.UtcNow);
        Check(inbox.Save([capture]) == 1 && inbox.SetWatched(capture.RequestId, true), "due watch fixture saved");
        var (app, window) = CreateWindow();
        // Shorten only the polling interval; use a real foreground download in the
        // normal WPF operation wrapper and an independent stalled watch request.
        FieldInfo Field(string name) => typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException(name);
        var timer = (DispatcherTimer)Field("watchTimer").GetValue(window)!;
        var operationField = Field("operation");
        var taskField = Field("watchTask");
        using var downloadListener = new TcpListener(IPAddress.Loopback, 0);
        downloadListener.Start();
        var downloadPort = ((IPEndPoint)downloadListener.LocalEndpoint).Port;
        var downloadAccepted = downloadListener.AcceptTcpClientAsync(timeout.Token).AsTask();
        var download = new Track { Url = $"http://127.0.0.1:{downloadPort}/download.wav", Selected = true };
        var execute = typeof(MainWindow).GetMethod("Execute", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Func<YtDlpEngine, CancellationToken, Task> action = (engine, token) => new DownloadQueue(engine).RunAsync([download], new DownloadOptions(Path.Combine(root, "downloads"), null, true), false, token);
        Task? foreground = null;
        window.Dispatcher.BeginInvoke(new Action(() => foreground = (Task)execute.Invoke(window, [action, true])!));
        PumpUntil(() => downloadAccepted.IsCompletedSuccessfully && foreground is { IsCompleted: false }, TimeSpan.FromSeconds(20));
        Check(downloadAccepted.IsCompletedSuccessfully && foreground is { IsCompleted: false }, "real foreground download stalled in operation wrapper");
        using var downloadConnection = downloadAccepted.Result;
        timer.Interval = TimeSpan.FromMilliseconds(100);
        PumpUntil(() => false, TimeSpan.FromMilliseconds(700));
        Check(taskField.GetValue(window) == null && !accepted.IsCompleted && download.State is "Resolving" or "Downloading", "due check deferred while real foreground download active");
        window.Close();
        PumpUntil(() => foreground!.IsCompleted && operationField.GetValue(window) == null, TimeSpan.FromSeconds(12));
        Check(foreground!.IsCompleted && download.State == "Cancelled" && timer.IsEnabled, "cancelled foreground close leaves scheduler enabled");
        PumpUntil(() => accepted.IsCompletedSuccessfully && taskField.GetValue(window) is Task { IsCompleted: false }, TimeSpan.FromSeconds(25));
        Check(accepted.IsCompletedSuccessfully && taskField.GetValue(window) is Task { IsCompleted: false }, "timer starts real due check when idle");
        using var connection = accepted.Result;
        var running = (Task)taskField.GetValue(window)!;
        var filter = Control<TextBox>(window, "QueueFilterBox");
        Check(filter.IsEnabled && Control<DataGrid>(window, "TracksGrid").IsEnabled, "window controls remain usable during scheduled check");
        filter.Text = "test";
        PumpUntil(() => false, TimeSpan.FromMilliseconds(500));
        Check(ReferenceEquals(running, taskField.GetValue(window)), "timer does not overlap an existing check");
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Close();
        PumpUntil(() => closed, TimeSpan.FromSeconds(12));
        Check(closed && running.IsCompleted && !timer.IsEnabled, "close cancels active watch and stops timer");
        Check(inbox.ReadSeen(capture.RequestId).Count == 0 && !inbox.Read().Single().WatchInitialized, "interrupted check marks no tracks seen");
        using var queue = new QueueStore(storage);
        Check(queue.CanSave && queue.Restore().Tracks.Count == 0, "cancelled watch releases queue ownership without adding rows");
        app.Shutdown();
        return 0;
    }

    private static void PumpUntil(Func<bool> predicate, TimeSpan limit)
    {
        var clock = Stopwatch.StartNew();
        while (!predicate() && clock.Elapsed < limit) PumpDispatcher();
    }
}
