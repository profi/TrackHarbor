using System.IO;
using System.Reflection;
using System.Windows.Controls;
using MusicDownloader.App;
using MusicDownloader.Core;

internal static partial class Program
{
    private static int ToolDetectionTest()
    {
        var root = Environment.GetEnvironmentVariable("TRACKHARBOR_DATA_ROOT");
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root) ||
            Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            throw new InvalidOperationException("Set TRACKHARBOR_DATA_ROOT to a new, empty test directory.");
        var engine = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_YTDLP");
        var ffmpeg = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_FFMPEG");
        var runtime = Environment.GetEnvironmentVariable("TRACKHARBOR_TEST_JS");
        if (!File.Exists(engine) || !Directory.Exists(ffmpeg) || !File.Exists(runtime))
            throw new InvalidOperationException("Set existing yt-dlp, FFmpeg and JavaScript runtime paths.");
        var storage = new Storage(root);
        storage.Save("settings.json", new AppSettings { EnginePath = engine!, FfmpegPath = ffmpeg!, JavaScriptRuntimePath = runtime!, Destination = Path.Combine(root, "downloads") });
        var (app, window) = CreateWindow();
        Task? detection = null;
        var method = typeof(MainWindow).GetMethod("DetectToolsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        window.Dispatcher.BeginInvoke(new Action(() => detection = (Task)method.Invoke(window, null)!));
        PumpUntil(() => detection is { IsCompleted: true }, TimeSpan.FromSeconds(50));
        Check(detection is { IsCompletedSuccessfully: true }, "real existing-tool detection finishes");
        Check(Control<TextBlock>(window, "EngineReady").Text == "Ready" && Control<TextBlock>(window, "FfmpegReady").Text == "Ready" &&
            Control<TextBlock>(window, "RuntimeReady").Text == "Ready", "all three tool readiness indicators show ready");
        Check(Control<TextBox>(window, "EnginePath").Text == engine && Control<TextBox>(window, "FfmpegPath").Text == ffmpeg &&
            Control<TextBox>(window, "RuntimePath").Text == runtime, "configured working paths win");
        var saved = storage.Read<AppSettings>("settings.json")!;
        Check(saved.EnginePath == engine && saved.FfmpegPath == ffmpeg && saved.JavaScriptRuntimePath == runtime, "existing paths persisted to isolated settings");
        Check(!Directory.Exists(Path.Combine(root, "tools")), "detection does not download or install tools");
        window.Close(); app.Shutdown();
        return 0;
    }
}
