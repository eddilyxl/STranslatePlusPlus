using Dapper;
using Dapper.Contrib.Extensions;
using Microsoft.Data.Sqlite;
using STranslate.Plugin;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace STranslate.Core;

public class SqlService
{
    private readonly string _connectionString;

    public SqlService() : this(DataLocation.DbConnectionString) { }

    internal SqlService(string connectionString) => _connectionString = connectionString;

    // 只索引有限长度的前缀，命中后仍按原文和语言精确匹配。
    private const string MatchKey = """
        FROM History WHERE SourceLang = @SourceLang AND TargetLang = @TargetLang
        AND substr(SourceText, 1, 64) = substr(@SourceText, 1, 64) AND SourceText = @SourceText
        ORDER BY Id LIMIT 1
        """;
    private const string FindHistory = "SELECT * " + MatchKey;
    private const string FindId = "SELECT Id " + MatchKey;
    private const string UpdateHistory = """
        UPDATE History SET Time = @Time, RawData = @RawData,
            EffectiveSourceLang = @EffectiveSourceLang, EffectiveTargetLang = @EffectiveTargetLang
        WHERE Id = @Id
        """;
    private const string TrimHistory = """
        DELETE FROM History WHERE Id IN (
            SELECT Id FROM History ORDER BY Id ASC
            LIMIT MAX((SELECT COUNT(*) FROM History) - @Count, 0)
        )
        """;

    private static object UpdatedValues(long id, HistoryModel history) =>
        new { Id = id, history.Time, history.RawData, history.EffectiveSourceLang, history.EffectiveTargetLang };

    #region Asynchronous method

    /// <summary>
    ///     创建数据库
    /// </summary>
    /// <returns></returns>
    public async Task InitializeDBAsync()
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        InitializeSchema(connection);
    }

    /// <summary>
    ///     删除记录
    /// </summary>
    /// <param name="history"></param>
    /// <returns></returns>
    public async Task<bool> DeleteDataAsync(HistoryModel history)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        return await connection.DeleteAsync(history);
    }

    /// <summary>
    ///     删除所有记录
    /// </summary>
    /// <returns></returns>
    public async Task<bool> DeleteAllDataAsync()
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        return await connection.DeleteAllAsync<HistoryModel>();
    }

    /// <summary>
    ///     插入数据(如果存在则更新)-异步
    /// </summary>
    /// <param name="history"></param>
    /// <param name="count"></param>
    /// <returns></returns>
    public async Task InsertOrUpdateDataAsync(HistoryModel history, long count)
    {
        if (count <= 0)
            return;

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        await SaveHistoryAsync(connection, history, count);
    }

    internal static async Task SaveHistoryAsync(SqliteConnection connection, HistoryModel history, long count)
    {
        if (count <= 0)
            return;

        using var transaction = connection.BeginTransaction();
        if (!await TryUpdateHistoryAsync(connection, history, transaction))
        {
            await connection.InsertAsync(history, transaction);
            if (count != long.MaxValue)
                await connection.ExecuteAsync(TrimHistory, new { Count = count }, transaction);
        }

        transaction.Commit();
    }

    /// <summary>
    ///     更新数据-异步
    /// </summary>
    /// <param name="history"></param>
    /// <returns></returns>
    public async Task UpdateAsync(HistoryModel history)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        await TryUpdateHistoryAsync(connection, history);
    }

    private static async Task<bool> TryUpdateHistoryAsync(
        SqliteConnection connection, HistoryModel history, SqliteTransaction? transaction = null)
    {
        var id = await connection.QueryFirstOrDefaultAsync<long?>(FindId, history, transaction);
        return id.HasValue &&
            await connection.ExecuteAsync(UpdateHistory, UpdatedValues(id.Value, history), transaction) > 0;
    }

    /// <summary>
    ///     查询数据
    /// </summary>
    /// <param name="content"></param>
    /// <param name="source"></param>
    /// <param name="target"></param>
    /// <returns></returns>
    public async Task<HistoryModel?> GetDataAsync(string content, string source, string target)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        return await connection.QueryFirstOrDefaultAsync<HistoryModel>(FindHistory,
            new { SourceText = content, SourceLang = source, TargetLang = target });
    }

    /// <summary>
    ///     模糊查询内容相关的结果
    /// </summary>
    /// <param name="content"></param>
    /// <returns></returns>
    public async Task<IEnumerable<HistoryModel>?> GetDataAsync(string content, CancellationToken? token = null)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(token ?? CancellationToken.None);

        return await SearchHistoryAsync(connection, content, token ?? CancellationToken.None);
    }

    internal static Task<IEnumerable<HistoryModel>> SearchHistoryAsync(
        SqliteConnection connection, string content, CancellationToken token = default)
    {
        const string query = """
            SELECT * FROM History WHERE instr(lower(SourceText), lower(@Content)) > 0
            ORDER BY Time DESC, Id DESC
            """;
        return connection.QueryAsync<HistoryModel>(new CommandDefinition(query, new { Content = content },
            cancellationToken: token));
    }

    /// <summary>
    ///     计算总数
    /// </summary>
    /// <returns></returns>
    public async Task<int> GetCountAsync()
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        return await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM History");
    }

    /// <summary>
    ///     查询所有数据
    /// </summary>
    /// <returns></returns>
    public async Task<IEnumerable<HistoryModel>> GetDataAsync()
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        // 使用 Dapper 执行查询数据的 SQL 语句
        return await connection.GetAllAsync<HistoryModel>();
    }

    /// <summary>
    ///     分页查询
    /// </summary>
    /// <param name="pageNum"></param>
    /// <param name="pageSize"></param>
    /// <returns></returns>
    public async Task<IEnumerable<HistoryModel>?> GetDataAsync(int pageNum, int pageSize)
    {
        if (pageNum <= 0 || pageSize <= 0)
            return [];

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        return await connection.QueryAsync<HistoryModel>(
            "SELECT * FROM History ORDER BY Time DESC, Id ASC LIMIT @PageSize OFFSET @Offset",
            new { PageSize = pageSize, Offset = (long)(pageNum - 1) * pageSize });
    }

    /// <summary>
    ///     游标分页
    /// </summary>
    /// <param name="pageSize"></param>
    /// <param name="cursor"></param>
    /// <returns></returns>
    public async Task<IEnumerable<HistoryModel>> GetDataCursorPagedAsync(int pageSize, DateTime cursor, long cursorId = 0)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        return await ReadHistoryPageAsync(connection, pageSize, cursor, cursorId);
    }

    internal static Task<IEnumerable<HistoryModel>> ReadHistoryPageAsync(
        SqliteConnection connection, int pageSize, DateTime cursor, long cursorId)
    {
        const string query = """
            SELECT * FROM History WHERE (Time, Id) < (@Cursor, @CursorId)
            ORDER BY Time DESC, Id DESC LIMIT @PageSize
            """;
        return connection.QueryAsync<HistoryModel>(query, new { PageSize = pageSize, Cursor = cursor, CursorId = cursorId });
    }

    internal async Task<string?> GetNavigationTextAsync(string content, string source, string target, bool isNext)
    {
        await using var connection = new SqliteConnection(_connectionString);
        // 空输入按时间取最近一条，其他情况按原有的插入顺序前后跳转。
        if (string.IsNullOrWhiteSpace(content))
            return await connection.ExecuteScalarAsync<string>(
                "SELECT SourceText FROM History WHERE Time = (SELECT MAX(Time) FROM History) ORDER BY Id LIMIT 1");

        var query = isNext
            ? "SELECT SourceText FROM History WHERE Id > (" + FindId + ") ORDER BY Id LIMIT 1"
            : "SELECT SourceText FROM History WHERE Id < (" + FindId + ") ORDER BY Id DESC LIMIT 1";
        return await connection.ExecuteScalarAsync<string>(query,
            new { SourceText = content, SourceLang = source, TargetLang = target });
    }

    /// <summary>
    ///     获取上一条记录
    /// </summary>
    /// <param name="history"></param>
    /// <returns></returns>
    public async Task<HistoryModel?> GetPreviousAsync(HistoryModel history)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        const string query = "SELECT * FROM History WHERE Id < @Id ORDER BY Id DESC LIMIT 1";
        return await connection.QueryFirstOrDefaultAsync<HistoryModel>(query, new { history.Id });
    }

    /// <summary>
    ///     获取下一条记录
    /// </summary>
    /// <param name="history"></param>
    /// <returns></returns>
    public async Task<HistoryModel?> GetNextAsync(HistoryModel history)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        const string query = "SELECT * FROM History WHERE Id > @Id ORDER BY Id ASC LIMIT 1";
        return await connection.QueryFirstOrDefaultAsync<HistoryModel>(query, new { history.Id });
    }

    #endregion Asynchronous method

    #region Synchronous method

    public void InitializeDB()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        InitializeSchema(connection);
    }

    /// <summary>
    ///     删除记录
    /// </summary>
    /// <param name="history"></param>
    /// <returns></returns>
    public bool DeleteData(HistoryModel history)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        return connection.Delete(history);
    }

    /// <summary>
    ///     删除所有记录
    /// </summary>
    /// <returns></returns>
    public bool DeleteAllData()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        return connection.DeleteAll<HistoryModel>();
    }

    /// <summary>
    ///     插入数据(如果存在则更新)
    /// </summary>
    /// <param name="history"></param>
    /// <param name="count"></param>
    /// <param name="forceWrite"></param>
    public void InsertOrUpdateData(HistoryModel history, long count, bool forceWrite = false)
    {
        if (count <= 0)
            return;

        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();
        if (forceWrite && connection.QueryFirstOrDefault<long?>(FindId, history, transaction) is long id)
        {
            connection.Execute(UpdateHistory, UpdatedValues(id, history), transaction);
        }
        else
        {
            connection.Insert(history, transaction);
            if (count != long.MaxValue)
                connection.Execute(TrimHistory, new { Count = count }, transaction);
        }
        transaction.Commit();
    }

    /// <summary>
    ///     查询所有数据
    /// </summary>
    /// <returns></returns>
    public IEnumerable<HistoryModel> GetData()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        // 使用 Dapper 执行查询数据的 SQL 语句
        return connection.GetAll<HistoryModel>();
    }

    /// <summary>
    ///     查询数据
    /// </summary>
    /// <param name="content"></param>
    /// <param name="source"></param>
    /// <param name="target"></param>
    /// <returns></returns>
    public HistoryModel? GetData(string content, string source, string target)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        return connection.QueryFirstOrDefault<HistoryModel>(FindHistory,
            new { SourceText = content, SourceLang = source, TargetLang = target });
    }

    private static void InitializeSchema(SqliteConnection connection)
    {
        connection.Execute("""
            CREATE TABLE IF NOT EXISTS History (
                Id INTEGER PRIMARY KEY AUTOINCREMENT, Time TEXT NOT NULL,
                SourceLang TEXT, TargetLang TEXT, EffectiveSourceLang TEXT, EffectiveTargetLang TEXT,
                SourceText TEXT, RawData TEXT, Favorite INTEGER, Remark TEXT
            );
            CREATE INDEX IF NOT EXISTS IX_History_Time ON History(Time DESC, Id DESC);
            CREATE INDEX IF NOT EXISTS IX_History_Text ON History(SourceLang, TargetLang, substr(SourceText, 1, 64));
            """);

        var columns = connection.Query<HistoryTableColumnInfo>("PRAGMA table_info(History);")
            .Select(column => column.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!columns.Contains(nameof(HistoryModel.EffectiveSourceLang)))
            connection.Execute("ALTER TABLE History ADD COLUMN EffectiveSourceLang TEXT;");

        if (!columns.Contains(nameof(HistoryModel.EffectiveTargetLang)))
            connection.Execute("ALTER TABLE History ADD COLUMN EffectiveTargetLang TEXT;");
    }

    private sealed class HistoryTableColumnInfo
    {
        public string Name { get; set; } = string.Empty;
    }

    #endregion Synchronous method
}

#region HistoryModel

[Table("History")]
public class HistoryModel
{
    [Key] public long Id { get; set; }

    /// <summary>
    ///     记录时间
    /// </summary>
    public DateTime Time { get; set; }

    /// <summary>
    ///     源语言
    /// </summary>
    public string SourceLang { get; set; } = string.Empty;

    /// <summary>
    ///     目标语言
    /// </summary>
    public string TargetLang { get; set; } = string.Empty;

    /// <summary>
    ///     实际参与翻译的源语言（识别后）
    /// </summary>
    public string? EffectiveSourceLang { get; set; }

    /// <summary>
    ///     实际参与翻译的目标语言（识别后）
    /// </summary>
    public string? EffectiveTargetLang { get; set; }

    /// <summary>
    ///     需翻译内容
    /// </summary>
    public string SourceText { get; set; } = string.Empty;

    /// <summary>
    ///     收藏
    /// </summary>
    public bool Favorite { get; set; }

    /// <summary>
    ///     备注
    /// </summary>
    public string Remark { get; set; } = "";

    /// <summary>
    ///     数据的 JSON 字符串表示(存储到数据库)
    /// </summary>
    public string RawData
    {
        get => JsonSerializer.Serialize(Data, JsonOption);
        set => Data = string.IsNullOrEmpty(value) ? [] : JsonSerializer.Deserialize<List<HistoryData>>(value, JsonOption) ?? [];
    }

    /// <summary>
    ///     数据列表(业务使用,不映射到数据库)
    /// </summary>
    [Write(false)]
    [Computed]
    public List<HistoryData> Data { get; set; } = [];

    public override bool Equals(object? obj)
    {
        if (obj is HistoryModel other)
            return Id == other.Id;  // 仅比较主键
        return false;
    }

    public override int GetHashCode() => Id.GetHashCode();

    internal bool HasData(Service svc)
    {
        if (svc.Plugin is ITranslatePlugin tPlugin)
            return Data.Any(d =>
                d.PluginID == svc.MetaData.PluginID &&
                d.ServiceID == svc.ServiceID &&
                OfflineFallback.Usable(d.TransResult) &&
                (svc.Options?.AutoBackTranslation != true || OfflineFallback.Usable(d.TransBackResult))
            );
        else
            return Data.Any(d =>
                d.PluginID == svc.MetaData.PluginID &&
                d.ServiceID == svc.ServiceID &&
                d.DictResult != null &&
                d.DictResult.ResultType != DictionaryResultType.None &&
                d.DictResult.ResultType != DictionaryResultType.Error
            );
    }

    internal HistoryData? GetData(Service svc) =>
        Data.FirstOrDefault(d => d.PluginID == svc.MetaData.PluginID && d.ServiceID == svc.ServiceID);

    internal static JsonSerializerOptions JsonOption { get; } =
        new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters =
            {
                new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)
            }
        };
}

public class HistoryData
{
    public string PluginID { get; set; } = string.Empty;
    public string ServiceID { get; set; } = string.Empty;
    public string? ServiceDisplayName { get; set; }
    public TranslateResult? TransResult { get; set; }
    public TranslateResult? TransBackResult { get; set; }
    public DictionaryResult? DictResult { get; set; }

    public HistoryData()
    {
    }

    public HistoryData(Service svc)
    {
        PluginID = svc.MetaData.PluginID;
        ServiceID = svc.ServiceID;
        ServiceDisplayName = svc.DisplayName;
    }
}

#endregion
