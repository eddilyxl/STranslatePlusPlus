using Dapper;
using Microsoft.Data.Sqlite;
using STranslate.Core;

namespace STranslate.Tests;

public class HistoryQueryTests
{
    [Fact]
    public async Task LegacyMigrationKeepsExactKeysAndNavigationOrder()
    {
        using var db = new SqliteConnection($"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");
        db.Open();
        db.Execute("""
            CREATE TABLE History (Id INTEGER PRIMARY KEY, Time TEXT NOT NULL, SourceLang TEXT,
                TargetLang TEXT, SourceText TEXT, RawData TEXT, Favorite INTEGER, Remark TEXT);
            INSERT INTO History VALUES (1,'2025-01-01','en','zh','first','[]',1,'keep');
            """);
        var svc = new SqlService(db.ConnectionString);
        svc.InitializeDB();
        await svc.InitializeDBAsync();
        var prefix = new string('x', 70);
        var time = new DateTime(2026, 1, 1);
        foreach (var (word, lang) in new[] { ("a", "zh"), ("b", "zh"), ("b", "ja") })
            await svc.InsertOrUpdateDataAsync(new HistoryModel
            {
                Time = time, SourceText = prefix + word, SourceLang = "en", TargetLang = lang
            }, long.MaxValue);
        Assert.Equal(4, await svc.GetCountAsync());
        Assert.Equal(3, svc.GetData(prefix + "b", "en", "zh")!.Id);
        Assert.Equal(4, (await svc.GetDataAsync(prefix + "b", "en", "ja"))!.Id);
        Assert.Null(await svc.GetDataAsync(prefix + "c", "en", "zh"));
        Assert.Equal(prefix + "a", await svc.GetNavigationTextAsync("", "en", "zh", false));
        Assert.Equal("first", await svc.GetNavigationTextAsync(prefix + "a", "en", "zh", false));
        Assert.Equal(prefix + "b", await svc.GetNavigationTextAsync(prefix + "a", "en", "zh", true));
        Assert.Null(await svc.GetNavigationTextAsync("missing", "en", "zh", true));
        Assert.Equal(new long[] { 4, 1 }, (await svc.GetDataAsync(2, 2))!.Select(item => item.Id));
        Assert.Empty((await svc.GetDataAsync(int.MaxValue, 2))!);
        await svc.UpdateAsync(new HistoryModel
        {
            Time = time.AddHours(1), SourceText = "first", SourceLang = "en", TargetLang = "zh",
            EffectiveSourceLang = "en", EffectiveTargetLang = "zh", Data = [new HistoryData { PluginID = "id" }]
        });
        var updated = (await svc.GetDataAsync("first", "en", "zh"))!;
        Assert.True(updated.Favorite);
        Assert.Equal("keep", updated.Remark);
        Assert.Equal("id", Assert.Single(updated.Data).PluginID);
        Assert.Equal("en", updated.EffectiveSourceLang);
        Assert.Equal("first", await svc.GetNavigationTextAsync("", "en", "zh", true));
    }

    [Fact]
    public async Task SyncSaveHonorsLimitAndPreservesExistingMetadata()
    {
        using var db = new SqliteConnection($"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");
        db.Open();
        var svc = new SqlService(db.ConnectionString);
        svc.InitializeDB();
        var first = new HistoryModel { SourceText = "one", Favorite = true, Remark = "keep" };
        svc.InsertOrUpdateData(first, 0);
        Assert.Equal(0, await svc.GetCountAsync());
        svc.InsertOrUpdateData(first, 1);
        svc.InsertOrUpdateData(new HistoryModel { SourceText = "one", EffectiveTargetLang = "zh" }, 1, true);
        var row = Assert.Single(svc.GetData());
        Assert.True(row.Favorite);
        Assert.Equal("keep", row.Remark);
        Assert.Equal("zh", row.EffectiveTargetLang);
        svc.InsertOrUpdateData(new HistoryModel { SourceText = "two" }, 1);
        Assert.Equal("two", Assert.Single(svc.GetData()).SourceText);
    }

    [Theory]
    [InlineData("O'Reilly", "o'reilly", "oreilly")]
    [InlineData("100% done", "%", "100 things done")]
    [InlineData("A_B", "_", "axb")]
    public async Task SearchTreatsInputAsLiteralText(string sourceText, string searchText, string otherText)
    {
        await using var connection = await OpenHistoryDatabaseAsync();
        await InsertAsync(connection, sourceText, DateTime.Now);
        await InsertAsync(connection, otherText, DateTime.Now);

        var result = Assert.Single(await SqlService.SearchHistoryAsync(connection, searchText));

        Assert.Equal(sourceText, result.SourceText);
    }

    [Fact]
    public async Task HistoryPaginationIncludesAllRecordsWithTheSameTimestamp()
    {
        await using var connection = await OpenHistoryDatabaseAsync();
        var time = new DateTime(2026, 1, 1, 12, 0, 0).AddTicks(123);
        await InsertAsync(connection, "older", time.AddSeconds(-1));
        for (var id = 2; id <= 4; id++)
            await InsertAsync(connection, $"same time {id}", time);

        var firstPage = (await SqlService.ReadHistoryPageAsync(connection, 2, DateTime.MaxValue, long.MaxValue)).ToArray();
        var cursor = firstPage[^1];
        var secondPage = (await SqlService.ReadHistoryPageAsync(connection, 2, cursor.Time, cursor.Id)).ToArray();

        Assert.Equal(new long[] { 4, 3, 2, 1 }, firstPage.Concat(secondPage).Select(item => item.Id));
    }

    [Fact]
    public async Task UpdatingHistoryAtCapacityPreservesOtherRecords()
    {
        await using var connection = await OpenHistoryDatabaseAsync();
        var time = new DateTime(2026, 1, 1, 12, 0, 0);
        await SqlService.SaveHistoryAsync(connection, new HistoryModel { SourceText = "first", Time = time }, 2);
        await SqlService.SaveHistoryAsync(connection, new HistoryModel { SourceText = "second", Time = time }, 2);
        var updatedTime = time.AddSeconds(1);

        await SqlService.SaveHistoryAsync(connection, new HistoryModel { SourceText = "second", Time = updatedTime }, 2);
        var updated = (await SqlService.ReadHistoryPageAsync(connection, 2, DateTime.MaxValue, long.MaxValue)).ToArray();

        Assert.Equal(new[] { "second", "first" }, updated.Select(item => item.SourceText));
        Assert.Equal(updatedTime, updated[0].Time);

        await SqlService.SaveHistoryAsync(connection, new HistoryModel { SourceText = "third", Time = updatedTime }, 2);
        var afterInsert = await SqlService.ReadHistoryPageAsync(connection, 3, DateTime.MaxValue, long.MaxValue);
        Assert.Equal(new[] { "third", "second" }, afterInsert.Select(item => item.SourceText));
    }

    private static async Task<SqliteConnection> OpenHistoryDatabaseAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await connection.ExecuteAsync("""
            CREATE TABLE History (
                Id INTEGER PRIMARY KEY AUTOINCREMENT, Time TEXT NOT NULL, SourceText TEXT,
                SourceLang TEXT, TargetLang TEXT, EffectiveSourceLang TEXT, EffectiveTargetLang TEXT,
                RawData TEXT, Favorite INTEGER, Remark TEXT
            )
            """);
        return connection;
    }

    private static Task InsertAsync(SqliteConnection connection, string sourceText, DateTime time) =>
        connection.ExecuteAsync("INSERT INTO History (SourceText, Time) VALUES (@sourceText, @time)", new { sourceText, time });
}
