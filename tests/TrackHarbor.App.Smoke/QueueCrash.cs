using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MusicDownloader.App;
using MusicDownloader.Core;

internal static partial class Program
{
    private const string MarkerName = "crash-test.profile";

    private static int CrashTest(string[] args)
    {
        var root = Environment.GetEnvironmentVariable("TRACKHARBOR_DATA_ROOT");
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root) || args.Length != 1)
            throw new InvalidOperationException("Set TRACKHARBOR_DATA_ROOT to a new, empty test directory.");
        if (args[0] == "--crash-test")
        {
            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
                throw new InvalidOperationException("Crash test requires a new empty directory.");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, MarkerName), "Isolated crash fixture");
            using (var child = StartChild("--crash-write"))
            {
                try
                {
                    var timer = Stopwatch.StartNew();
                    while (!File.Exists(Path.Combine(root, "ready-to-kill")) && !child.HasExited && timer.Elapsed < TimeSpan.FromSeconds(35))
                        Thread.Sleep(50);
                    Check(!child.HasExited && File.Exists(Path.Combine(root, "ready-to-kill")), "real stalled download saved to disk");
                }
                finally { StopChild(child); }
            }
            RunChild("--crash-reopen");
            File.WriteAllText(Path.Combine(root, "queue.json"), "{ invalid queue JSON");
            RunChild("--corrupt-reopen");
            return 0;
        }
        if (!File.Exists(Path.Combine(root, MarkerName)))
            throw new InvalidOperationException("Child mode requires an isolated crash-test profile.");
        return args[0] switch
        {
            "--crash-write" => WriteAndWait(root),
            "--crash-reopen" => Reopen(root, false),
            "--corrupt-reopen" => Reopen(root, true),
            _ => throw new ArgumentException("Unknown smoke mode.")
        };
    }

    private static Process StartChild(string mode)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("No process path.");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(Program).Assembly.Location);
        info.ArgumentList.Add(mode);
        return Process.Start(info) ?? throw new InvalidOperationException("Cannot start smoke child.");
    }

    private static void StopChild(Process child)
    {
        if (!child.HasExited) child.Kill(entireProcessTree: true);
        if (!child.WaitForExit(10000)) throw new InvalidOperationException("Smoke child did not exit.");
    }

    private static void RunChild(string mode)
    {
        using var child = StartChild(mode);
        try { Check(child.WaitForExit(25000) && child.ExitCode == 0, mode + " completed"); }
        finally { StopChild(child); }
    }

    private static (App, MainWindow) CreateWindow()
    {
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        return (app, new MainWindow());
    }

    private static int WriteAndWait(string root)
    {
        var enginePath = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_YTDLP");
        var ffmpeg = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_FFMPEG");
        if (!File.Exists(enginePath) || !Directory.Exists(ffmpeg)) throw new InvalidOperationException("Set existing tool paths.");
        var storage = new Storage(root);
        var settings = new AppSettings { EnginePath = enginePath!, FfmpegPath = ffmpeg!, Destination = Path.Combine(root, "downloads") };
        storage.Save("settings.json", settings);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var accepted = listener.AcceptTcpClientAsync(cancellation.Token).AsTask();
        var (app, window) = CreateWindow();
        var rows = (IList)Control<DataGrid>(window, "TracksGrid").ItemsSource;
        var active = new Track { Url = $"http://127.0.0.1:{port}/stall.wav", Title = "Active", Selected = true };
        rows.Add(active);
        rows.Add(new Track { Url = "https://example.invalid/unselected", Title = "Unselected", Selected = false });
        rows.Add(new Track { Url = "https://example.invalid/failed", Title = "Failed", Selected = true, State = "Failed" });
        var job = new DownloadQueue(new YtDlpEngine(settings, storage)).RunAsync([active], new DownloadOptions(settings.Destination, null, true), false, cancellation.Token);
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(30) && !job.IsCompleted)
        {
            PumpDispatcher();
            if (accepted.IsCompletedSuccessfully && HasActiveSnapshot(root))
            {
                using var connection = accepted.Result;
                File.WriteAllText(Path.Combine(root, "ready-to-kill"), "Persisted real interrupted download");
                while (!cancellation.IsCancellationRequested) PumpDispatcher();
                break;
            }
        }
        cancellation.Cancel();
        while (!job.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(58)) PumpDispatcher();
        window.Close(); app.Shutdown();
        throw new InvalidOperationException("Parent did not terminate the active download child.");
    }

    private static bool HasActiveSnapshot(string root)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "queue.json")));
            var rows = document.RootElement.GetProperty("Rows");
            return rows.GetArrayLength() == 3 && rows[0].GetProperty("State").GetString() is "Resolving" or "Downloading";
        }
        catch (IOException) { return false; }
        catch (JsonException) { return false; }
    }

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static int Reopen(string root, bool corrupt)
    {
        var (app, window) = CreateWindow();
        var rows = Control<DataGrid>(window, "TracksGrid").ItemsSource.Cast<Track>().ToArray();
        var notice = Control<TextBlock>(window, "QueuePersistenceNotice").Text;
        if (corrupt)
        {
            Check(rows.Length == 0, "corrupt queue opens empty");
            Check(File.Exists(Path.Combine(root, "queue.json.bad")) && notice.Contains(".bad"), "corrupt queue backed up and warning visible");
        }
        else
        {
            Check(rows.Select(t => t.Title).SequenceEqual(new[] { "Active", "Unselected", "Failed" }), "crash recovery preserves row order");
            Check(rows[0].Selected && !rows[1].Selected && rows[2].Selected, "crash recovery preserves selections");
            Check(rows[0].State == "Ready" && rows[2].State == "Failed", "active job reset to Ready, failed remains Failed");
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromMilliseconds(800)) PumpDispatcher();
            Check(rows[0].State == "Ready" && notice.Contains("Restored 3"), "no automatic restart after crash");
        }
        window.Close(); app.Shutdown();
        return 0;
    }
}
