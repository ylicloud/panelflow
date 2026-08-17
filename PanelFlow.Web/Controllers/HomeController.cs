using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using PanelFlow.Web.Extensions;
using PanelFlow.Web.Filters;
using PanelFlow.Web.Models;

namespace PanelFlow.Web.Controllers;

[RoleAuthorize]
public class HomeController : Controller
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IWebHostEnvironment _env;
    private readonly ILogger<HomeController> _logger;

    public HomeController(IWebHostEnvironment env, ILogger<HomeController> logger)
    {
        _env = env;
        _logger = logger;
    }

    [HttpGet]
    public IActionResult Index()
    {
        var releases = LoadReleases();
        var latest = releases.FirstOrDefault();
        var appVersion = GetAppVersion();

        var vm = new HomeIndexViewModel
        {
            User = HttpContext.Session.GetLoginUser(),
            AppVersion = string.IsNullOrWhiteSpace(latest?.Version) ? appVersion : latest.Version,
            AppBuild = latest?.Build ?? string.Empty,
            Releases = releases
        };

        return View(vm);
    }

    private IReadOnlyList<ReleaseInfo> LoadReleases()
    {
        var path = Path.Combine(_env.WebRootPath, "data", "releases.json");
        if (!System.IO.File.Exists(path))
        {
            _logger.LogWarning("未找到发布说明文件: {Path}", path);
            return [];
        }

        try
        {
            var json = System.IO.File.ReadAllText(path);
            var list = JsonSerializer.Deserialize<List<ReleaseInfo>>(json, JsonOptions) ?? [];
            return list;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "读取发布说明失败: {Path}", path);
            return [];
        }
    }

    private static string GetAppVersion()
    {
        var informational = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
        {
            // 去掉可能附带的 +gitsha 后缀
            var plus = informational.IndexOf('+');
            return plus > 0 ? informational[..plus] : informational;
        }

        return typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}
