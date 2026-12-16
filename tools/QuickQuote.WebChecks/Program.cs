using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NPOI.XSSF.UserModel;
using PanelFlow.Core.Interfaces;
using PanelFlow.Core.Models;
using PanelFlow.Core.Models.QuickQuote;
using PanelFlow.Core.Services;
using PanelFlow.Web.Controllers;
using PanelFlow.Web.Extensions;

// 独立的本机测试宿主：不启动网站 Program，不读取网站配置或连接业务库。
if (args is not ["--test"]) throw new ArgumentException("请在仓库根目录使用 --test");
const string local = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;Encrypt=false;Pooling=false";
var database = $"PanelFlow_QQ_Web_{Guid.NewGuid():N}";
var connection = $"{local};Initial Catalog={database}";
var sql = await File.ReadAllTextAsync("Docs/快速报价/08-M3-QuickQuote.sql");
await using var master = new SqlConnection($"{local};Initial Catalog=master");
await master.OpenAsync();
async Task Execute(SqlConnection db, string text)
{
    await using var command = new SqlCommand(text, db);
    await command.ExecuteNonQueryAsync();
}
await Execute(master, $"CREATE DATABASE [{database}]");
try
{
    await Execute(master, $"ALTER DATABASE [{database}] SET COMPATIBILITY_LEVEL = 160");
    await using (var db = new SqlConnection(connection))
    {
        await db.OpenAsync();
        await Execute(db, sql);
    }
    var root = Directory.CreateTempSubdirectory("PanelFlow_WebChecks_");
    try { await TestAsync(root.FullName, connection); }
    finally { root.Delete(recursive: true); }
}
finally
{
    await Execute(master, $"DROP DATABASE [{database}]");
    Console.WriteLine("临时 Web 测试库已清理。");
}

static async Task TestAsync(string root, string connection)
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException($"M4 断言失败：{name}");
    }
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        ApplicationName = typeof(QuickQuoteController).Assembly.GetName().Name, ContentRootPath = root
    });
    builder.Configuration.Sources.Clear();
    builder.Configuration.AddInMemoryCollection();
    builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
    builder.Services.AddDistributedMemoryCache();
    builder.Services.AddSession();
    builder.Services.AddControllersWithViews();
    Check(!builder.AddQuickQuote(), "无配置默认关闭");
    builder.Configuration["QuickQuote:Enabled"] = "true";
    builder.Configuration["ConnectionStrings:QuickQuote"] = connection;
    builder.Configuration["QuickQuote:PrivateRoot"] = Path.Combine(root, "wwwroot", "uploads");
    Check(!builder.AddQuickQuote(), "拒绝公开目录");
    builder.Configuration["QuickQuote:PrivateRoot"] = Path.Combine(root, "originals");
    Check(builder.AddQuickQuote(), "启用独立草稿库");
    var permissions = new PermissionService(true);
    builder.Services.AddSingleton<IPermissionService>(permissions);
    Check(!new PermissionService().HasAccess(RoleNames.Quoter, "QuickQuote", "Index") &&
        !permissions.HasAccess(RoleNames.ProductionManager, "QuickQuote", "Index"), "开关及角色菜单");
    await using var app = builder.Build();
    app.UseRouting();
    app.UseSession();
    app.Use(async (context, next) =>
    {
        if (context.Request.RouteValues["controller"]?.ToString() != "QuickQuote")
        {
            context.Response.StatusCode = 404;
            return;
        }
        context.Session.SetLoginUser(new LoginUser { UserName = "本机测试", RoleName = RoleNames.Quoter });
        await next();
    });
    app.MapControllerRoute("default", "{controller}/{action}");
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/QuickQuote/") };
    var html = await client.GetStringAsync("Index");
    Check(html.Contains("我的快速报价") && html.Contains("quick-quote-review.js") &&
        html.Contains("/QuickQuote/Index"), "Razor 页面及菜单");
    var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    Check(token.Length > 0, "防伪表单");
    client.DefaultRequestHeaders.Add("RequestVerificationToken", token);

    async Task<DraftSummary> Post(string path, object body)
    {
        using var response = await client.PostAsJsonAsync(path, body);
        if (!response.IsSuccessStatusCode) throw new Exception($"{path} {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<DraftSummary>())!;
    }
    using var workbook = new XSSFWorkbook();
    var sheet = workbook.CreateSheet("P101");
    var header = sheet.CreateRow(0);
    var line = sheet.CreateRow(1);
    string[] titles = ["柜号", "名称", "型号规格", "数量", "单位"];
    string[] values = ["P101", "风机", "AX-01", "10", "只"];
    for (var i = 0; i < titles.Length; i++)
    {
        header.CreateCell(i).SetCellValue(titles[i]);
        line.CreateCell(i).SetCellValue(values[i]);
    }
    using var buffer = new MemoryStream();
    workbook.Write(buffer, true);
    var initial = await Post("Create", new { requestId = Guid.NewGuid(), files = new[]
    {
        new DraftSelection(Guid.NewGuid(), "测试/P101.xlsx", buffer.Length), new DraftSelection(Guid.NewGuid(), "忽略.pdf", 5)
    } });
    var draftId = initial.Revision.DraftId;
    async Task<DraftSnapshot> Get() => (await client.GetFromJsonAsync<DraftSnapshot>($"Snapshot?draftId={draftId}"))!;
    var fileId = (await Get()).Files.Single().FileId;
    using var content = new ByteArrayContent(buffer.ToArray());
    content.Headers.ContentType = new("application/octet-stream");
    using var upload = await client.PostAsync($"Process?draftId={draftId}&fileId={fileId}&rowVersion={Uri.EscapeDataString(initial.Revision.RowVersion)}", content);
    upload.EnsureSuccessStatusCode();
    var ready = await Get();
    Check(ready.Draft.CurrentStep == 3 && ready.PendingRows == 1, "自动识别");
    var rescan = await Post("Replace", new { draftId, ready.Draft.Revision.RowVersion, fileId,
        byteLength = buffer.Length, reuseOriginal = true });
    fileId = (await Get()).Files.Single().FileId;
    using var empty = new ByteArrayContent([]);
    empty.Headers.ContentType = new("application/octet-stream");
    using var retry = await client.PostAsync($"Process?draftId={draftId}&fileId={fileId}&reuseOriginal=true&rowVersion={Uri.EscapeDataString(rescan.Revision.RowVersion)}", empty);
    retry.EnsureSuccessStatusCode();
    ready = await Get();
    Check(ready.Draft.CurrentStep == 3 && ready.Files.Single().FileVersion == 2, "原件重新识别");
    var cabinetId = ready.Units.Single().CabinetId;
    var units = new { draftId, ready.Draft.Revision.RowVersion, edits = new[] { new DraftUnitEdit(cabinetId, "P101", 1, "Full") } };
    var review = await Post("Units", units);
    using var stale = await client.PostAsJsonAsync("Units", units);
    Check(stale.StatusCode == HttpStatusCode.Conflict, "旧窗口拒绝");
    var rows = await client.GetFromJsonAsync<DraftRowInfo[]>($"Rows?draftId={draftId}&sheetId={ready.Sheets.Single().SheetId}");
    var sourceRowId = rows!.Single(r => r.RowNo == 2).SourceRowId;
    var preview = await Post("Review", new { draftId, review.Revision.RowVersion, edits = new[]
    {
        new { sourceRowId, disposition = "Include", component = new { Name = "风机", Spec = "AX-01", Quantity = "10", Unit = "只" },
            qtyMode = "Total", expectedUnits = 1, purchaseFlag = 0, allocations = new[] { new { cabinetId, quantity = "10" } } }
    } });
    Check(preview.CurrentStep == 5 && (await Get()).Totals.Single().PurchaseFlag == 0, "客供核对");
    var frozen = await Post("Confirm", preview.Revision);
    Check(frozen.State == "Confirmed" && frozen.CurrentStep == 6, "仅冻结草稿");
    var reopened = await Post("Reopen", new { draftId, frozen.Revision.RowVersion, step = 4, reason = "核对" });
    var next = await Post("Review", new { draftId, reopened.Revision.RowVersion, edits = Array.Empty<DraftRowEdit>() });
    Check(next.CurrentStep == 5, "回退后无待处理项仍可继续");
    Console.WriteLine("M4 本机 HTTP：配置、菜单、Razor、Excel 上传、核对、并发、确认与回退通过。");
    await app.StopAsync();
}
