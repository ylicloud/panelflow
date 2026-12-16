using Microsoft.EntityFrameworkCore;
using PanelFlow.Core.Interfaces;
using PanelFlow.Infrastructure.Data;
using PanelFlow.Infrastructure.Services;
using PanelFlow.Infrastructure.Services.QuickQuote;

namespace PanelFlow.Web.Extensions;

public static class QuickQuoteRegistration
{
    // 旧站点没有草稿库时既不显示菜单，也不解析业务库连接串作为后备。
    public static bool AddQuickQuote(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        if (!config.GetValue<bool>("QuickQuote:Enabled")) return false;
        var connection = config.GetConnectionString("QuickQuote");
        var root = config["QuickQuote:PrivateRoot"];
        if (string.IsNullOrWhiteSpace(connection) || string.IsNullOrWhiteSpace(root) ||
            !Path.IsPathFullyQualified(root)) return false;

        var webRoot = builder.Environment.WebRootPath ?? Path.Combine(builder.Environment.ContentRootPath, "wwwroot");
        var relative = Path.GetRelativePath(webRoot, root);
        if (!Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return false;

        var options = new DraftStorageOptions(Path.GetFullPath(root));
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(new BomScanLimits(MaxBytes: options.MaxFileBytes));
        builder.Services.AddSingleton<IBomWorkbookScanner, BomWorkbookScanner>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddDbContextFactory<QuickQuoteDbContext>(db =>
            db.UseSqlServer(connection, sql => sql.UseCompatibilityLevel(160)));
        builder.Services.AddScoped<IQuickQuoteDraftService, QuickQuoteDraftService>();
        return true;
    }
}
