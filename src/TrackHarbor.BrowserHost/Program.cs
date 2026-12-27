using System.Buffers.Binary;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MusicDownloader.Core;

var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicDownloader");
var registration = new ChromeRegistration(root, Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..")));
if (args is ["--register"] or ["--unregister"] or ["--status"])
{
    try
    {
        if (args[0] == "--register") registration.Register();
        if (args[0] == "--unregister") registration.Unregister();
        Console.WriteLine(registration.Status());
        return 0;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
    {
        Console.Error.WriteLine("Could not update the TrackHarbor Chrome host registration.");
        return 1;
    }
}

if (args.Length == 0 || !string.Equals(args[0], ChromeRegistration.Origin, StringComparison.Ordinal))
    return 1;

using var input = Console.OpenStandardInput();
using var output = Console.OpenStandardOutput();
var length = new byte[sizeof(int)];
string status;
try
{
    input.ReadExactly(length);
    var size = BinaryPrimitives.ReadInt32LittleEndian(length);
    if (size is <= 0 or > 65536)
        throw new InvalidDataException();

    var body = new byte[size];
    input.ReadExactly(body);
    var request = JsonSerializer.Deserialize<CaptureRequest>(body, JsonSerializerOptions.Web);
    if (request is not { Version: 1, Url: { Length: > 0 and <= 8192 } url }
        || request.RequestId == Guid.Empty || request.Title is { Length: > 512 }
        || !InboxStore.IsSourceUrl(url))
        throw new InvalidDataException();

    Directory.CreateDirectory(root);
    var inbox = new InboxStore(Path.Combine(root, "inbox.db"));
    var saved = inbox.Save([new(request.RequestId, url, DateTimeOffset.UtcNow, request.Title)]);
    status = saved == 1 ? "added" : "duplicate";
    try { registration.RecordContact(); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
}
catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or JsonException)
{
    status = "invalid";
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
{
    status = "unavailable";
}

var response = JsonSerializer.SerializeToUtf8Bytes(new { status });
BinaryPrimitives.WriteInt32LittleEndian(length, response.Length);
output.Write(length);
output.Write(response);
output.Flush();
return 0;

internal sealed record CaptureRequest(int Version, Guid RequestId, string? Url, string? Title);
