using Microsoft.Data.Sqlite;

namespace STranslate.Tests;

public class SqliteNativeLibraryTests
{
    [Fact]
    public async Task InMemoryDatabase_ExecutesSqlWithResolvedNativeLibrary()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT sqlite_version()";

        var version = (string?)await command.ExecuteScalarAsync();

        Assert.False(string.IsNullOrWhiteSpace(version));
    }
}
