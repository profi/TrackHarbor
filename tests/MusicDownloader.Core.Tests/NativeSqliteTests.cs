using Microsoft.Data.Sqlite;
using Xunit;

namespace MusicDownloader.Core.Tests;

public class NativeSqliteTests
{
    [Fact]
    public void LoadedNativeSqliteIncludesThe3540Fixes()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        Assert.True(Version.Parse(connection.ServerVersion) >= new Version(3, 54, 0),
            $"Loaded SQLite {connection.ServerVersion}; 3.54.0 or later is required.");
    }
}
