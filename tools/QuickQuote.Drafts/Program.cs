using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PanelFlow.Infrastructure.Data;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
if (args is not (["--generate-sql" or "--test"] or ["--test", _]))
{
    Console.Error.WriteLine("从仓库根目录运行：--generate-sql 生成脚本；--test 仅使用本机临时 LocalDB。");
    return 2;
}
const string scriptPath = "Docs/快速报价/08-M3-QuickQuote.sql";
const string local = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;Encrypt=false;Pooling=false;Connect Timeout=30";
var name = "PanelFlow_QQ_Test_" + Guid.NewGuid().ToString("N");
var factory = new LocalFactory($"{local};Initial Catalog={name}");
await using var model = await factory.CreateDbContextAsync();
var tables = model.Model.GetEntityTypes().Select(e => e.GetTableName()!).Order(StringComparer.Ordinal).ToArray();
if (tables.Length != 11 || tables.Any(t => !t.StartsWith("QQ_", StringComparison.Ordinal)))
    throw new InvalidOperationException("草稿上下文含非预期对象。");
var ddl = Regex.Replace(model.Database.GenerateCreateScript().ReplaceLineEndings("\n"), @"(?m)^GO[ \t]*$", "");
var script = $"""
    -- 由 QuickQuote.Drafts --generate-sql 从独立 EF 模型生成。仅在经确认的目标库首次执行。
    -- 已存在任一同名对象时停止，不覆盖、不删表、不自动升级。
    SET XACT_ABORT ON;
    SET ANSI_NULLS ON;
    SET QUOTED_IDENTIFIER ON;
    SET ANSI_PADDING ON;
    SET ANSI_WARNINGS ON;
    SET ARITHABORT ON;
    SET CONCAT_NULL_YIELDS_NULL ON;
    SET NUMERIC_ROUNDABORT OFF;
    IF DB_ID() <= 4 OR @@TRANCOUNT <> 0 THROW 51000, N'请在独立用户库会话中执行', 1;
    IF EXISTS (SELECT 1 FROM sys.objects WHERE schema_id = SCHEMA_ID('dbo') AND name IN ('{string.Join("','", tables)}'))
        THROW 51001, N'已存在快速报价对象，请先核对结构，禁止覆盖', 1;
    BEGIN TRY
    BEGIN TRANSACTION;
    {ddl.Trim()}
    COMMIT;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0 ROLLBACK;
        THROW;
    END CATCH;
    """;
if (args[0] == "--generate-sql")
{
    await File.WriteAllTextAsync(scriptPath, script.ReplaceLineEndings("\n") + "\n", new UTF8Encoding(true));
    Console.WriteLine($"已生成 {tables.Length} 张草稿表的脚本，未连接数据库。");
    return 0;
}
if ((await File.ReadAllTextAsync(scriptPath)).Trim().ReplaceLineEndings() != script.ReplaceLineEndings())
    throw new InvalidOperationException("SQL 文件与 EF 模型不一致。");

// 不读取网站连接串。不接受外部数据库名；仅清理本次确实创建成功的随机测试库。
await using var master = new SqlConnection($"{local};Initial Catalog=master");
await master.OpenAsync();
async Task Execute(SqlConnection connection, string sql)
{
    await using var command = new SqlCommand(sql, connection);
    await command.ExecuteNonQueryAsync();
}
await Execute(master, $"CREATE DATABASE [{name}]");
try
{
    await Execute(master, $"ALTER DATABASE [{name}] SET COMPATIBILITY_LEVEL = 160");
    await using var connection = new SqlConnection(factory.Connection);
    await connection.OpenAsync();
    await Execute(connection, script);
    try
    {
        await Execute(connection, script);
        throw new InvalidOperationException("重复部署未被阻止。");
    }
    catch (SqlException ex) when (ex.Number == 51001) { }
    Console.WriteLine("LocalDB 兼容级别 160：11 张表建表及重复部署保护通过。");
    var originals = Directory.CreateTempSubdirectory("PanelFlow_QQ_");
    try
    {
        await DraftChecks.RunAsync(factory, originals.FullName);
        if (args.Length == 2) await DraftChecks.SamplesAsync(factory, originals.FullName, args[1]);
    }
    finally { originals.Delete(recursive: true); }
}
finally
{
    await Execute(master, $"DROP DATABASE [{name}]");
    Console.WriteLine("本次临时测试库已清理。");
}
return 0;

internal sealed class LocalFactory(string connection) : IDbContextFactory<QuickQuoteDbContext>
{
    public string Connection => connection;
    public QuickQuoteDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<QuickQuoteDbContext>().UseSqlServer(connection,
            sql => sql.UseCompatibilityLevel(160)).Options);
    public Task<QuickQuoteDbContext> CreateDbContextAsync(CancellationToken token = default) =>
        Task.FromResult(CreateDbContext());
}
