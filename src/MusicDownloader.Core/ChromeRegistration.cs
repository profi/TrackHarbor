using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;

namespace MusicDownloader.Core;

[SupportedOSPlatform("windows")]
public sealed class ChromeRegistration(string dataDirectory, string packageDirectory)
{
    public const string HostName = "com.trackharbor.capture";
    public const string ExtensionId = "kpfinhkfgaocenbkcjbinlcpljjablhk";
    public const string Origin = "chrome-extension://" + ExtensionId + "/";
    private const string RegistryPath = @"Software\Google\Chrome\NativeMessagingHosts\" + HostName;
    public string ExtensionDirectory => Path.Combine(packageDirectory, "extension", "chrome");
    private string HostPath => Path.Combine(packageDirectory, "browser-host", "TrackHarbor.BrowserHost.exe");
    private string ManifestPath => Path.Combine(dataDirectory, "chrome-native-host.json");
    private string ContactPath => Path.Combine(dataDirectory, "chrome-last-contact");

    public string Status()
    {
        if (!File.Exists(HostPath) || !File.Exists(Path.Combine(ExtensionDirectory, "manifest.json")))
            return "Chrome integration files are missing. Build the full TrackHarbor package.";
        using var registry = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry32);
        using var key = registry.OpenSubKey(RegistryPath);
        if (key == null)
            return "Host registration is missing. Click Register / repair host.";
        if (!string.Equals(key.GetValue(null) as string, ManifestPath, StringComparison.OrdinalIgnoreCase) || !ManifestMatches())
            return "Host registration points to a different or missing package. Click Register / repair host.";

        return File.Exists(ContactPath)
            ? $"Host registered. Last Chrome contact {File.GetLastWriteTime(ContactPath):g}."
            : "Host registered. Load the extension in Chrome and send a link to verify the connection.";
    }

    public void Register()
    {
        if (!File.Exists(HostPath) || !File.Exists(Path.Combine(ExtensionDirectory, "manifest.json")))
            throw new FileNotFoundException("Build the full TrackHarbor package before registering the Chrome host.");

        Directory.CreateDirectory(dataDirectory);
        var temporaryPath = Path.Combine(dataDirectory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(new
            {
                name = HostName,
                description = "Send links to the TrackHarbor inbox",
                path = HostPath,
                type = "stdio",
                allowed_origins = new[] { Origin }
            }));
            File.Move(temporaryPath, ManifestPath, true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }

        using var registry = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry32);
        using var key = registry.CreateSubKey(RegistryPath);
        key.SetValue("", ManifestPath, RegistryValueKind.String);
    }

    public void Unregister()
    {
        using var registry = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry32);
        registry.DeleteSubKey(RegistryPath, throwOnMissingSubKey: false);
        File.Delete(ManifestPath);
        File.Delete(ContactPath);
    }

    public void RecordContact() => File.WriteAllText(ContactPath, "");

    private bool ManifestMatches()
    {
        if (!File.Exists(ManifestPath)) return false;
        try
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(ManifestPath));
            var root = manifest.RootElement;
            return root.GetProperty("name").GetString() == HostName
                && root.GetProperty("type").GetString() == "stdio"
                && string.Equals(root.GetProperty("path").GetString(), HostPath, StringComparison.OrdinalIgnoreCase)
                && root.GetProperty("allowed_origins").EnumerateArray().Select(item => item.GetString())
                    .SequenceEqual(new[] { Origin });
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }
}
