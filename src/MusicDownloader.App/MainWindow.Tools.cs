using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MusicDownloader.Core;

namespace MusicDownloader.App;

public partial class MainWindow
{
    private string ToolsRoot => Path.Combine(storage.Root, "tools");
    private TextBox ToolPath(ToolKind kind) => kind switch { ToolKind.YtDlp => EnginePath, ToolKind.Ffmpeg => FfmpegPath, _ => RuntimePath };
    private TextBlock ToolStatus(ToolKind kind) => kind switch { ToolKind.YtDlp => EngineReady, ToolKind.Ffmpeg => FfmpegReady, _ => RuntimeReady };
    private void SetToolPath(ToolKind kind, string path)
    {
        ToolPath(kind).Text = path;
        switch (kind)
        {
            case ToolKind.YtDlp: settings.EnginePath = path; break;
            case ToolKind.Ffmpeg: settings.FfmpegPath = path; break;
            case ToolKind.Deno: settings.JavaScriptRuntimePath = path; break;
        }
    }

    private async Task DetectToolsAsync()
    {
        await RunToolOperationAsync(async token =>
        {
            foreach (var kind in Enum.GetValues<ToolKind>())
            {
                var found = await ToolDetection.FindAsync(kind, ToolPath(kind).Text.Trim(), ToolsRoot, token);
                ToolStatus(kind).Text = found == null ? "Missing" : "Ready";
                if (found != null) SetToolPath(kind, found);
            }
            try { SaveSettings(); } catch (InvalidOperationException ex) { Status.Text = ex.Message; return; }
            Status.Text = EngineReady.Text == "Ready" && FfmpegReady.Text == "Ready"
                ? "Download tools ready. JavaScript runtime: " + RuntimeReady.Text
                : "Missing download tools. Open Settings > Tools to install or choose existing paths.";
        });
    }

    private async void InstallTool_Click(object sender, RoutedEventArgs e)
    {
        if (operation != null || sender is not Button { Tag: string tag } || !Enum.TryParse<ToolKind>(tag, out var kind)) return;
        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64)
        { Status.Text = "Guided setup currently supports Windows x64. Choose an existing compatible executable instead."; return; }
        var package = ToolCatalog.Get(kind);
        var advisory = kind == ToolKind.Ffmpeg ? "\n\nFFmpeg 9.1 has known, unpatched security advisories, and TrackHarbor's exposure to them has not been fully assessed. Read docs/tool-sources.md in the TrackHarbor folder before installing." : "";
        if (MessageBox.Show(this, $"Install {kind} {package.Version}?\nDownload size: {package.Size}\nSource: {package.Source}\n\nThe publisher checksum is verified before running the tool. Existing versions are preserved.{advisory}", "Confirm tool installation", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await RunToolOperationAsync(async token =>
        {
            using var client = ToolInstaller.CreateClient();
            var progress = new Progress<long>(bytes => Status.Text = $"Downloading {kind}: {bytes / 1_000_000.0:F1} MB");
            Status.Text = $"Preparing {kind} installation...";
            var path = await new ToolInstaller(ToolsRoot, client).InstallAsync(kind, progress, token);
            var previous = ToolPath(kind).Text;
            SetToolPath(kind, path);
            try { storage.Save("settings.json", settings); }
            catch { SetToolPath(kind, previous); throw; }
            ToolStatus(kind).Text = "Ready";
            Status.Text = $"{kind} installed and verified. Previous versions were preserved.";
        });
    }

    private async Task RunToolOperationAsync(Func<CancellationToken, Task> action)
    {
        if (operation != null) return;
        operation = new();
        InputPanel.IsEnabled = OptionsPanel.IsEnabled = QueueActions.IsEnabled = SettingsPanel.IsEnabled = TracksGrid.IsEnabled = false;
        CancelButton.IsEnabled = true;
        try { await StopWatchCheckAsync(); await action(operation.Token); }
        catch (OperationCanceledException) { Status.Text = "Tool setup cancelled. Existing working paths preserved."; }
        catch (InvalidDataException ex) { Status.Text = ex.Message; }
        catch (Exception) { Status.Text = "Tool setup failed. Check the connection and permissions. Existing installations were preserved."; }
        finally { operation.Dispose(); operation = null; InputPanel.IsEnabled = OptionsPanel.IsEnabled = QueueActions.IsEnabled = SettingsPanel.IsEnabled = TracksGrid.IsEnabled = true; CancelButton.IsEnabled = false; }
    }
}
