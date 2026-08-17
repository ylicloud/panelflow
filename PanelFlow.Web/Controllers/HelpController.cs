using Microsoft.AspNetCore.Mvc;
using PanelFlow.Web.Filters;
using PanelFlow.Web.Help;

namespace PanelFlow.Web.Controllers;

[RoleAuthorize]
public class HelpController : Controller
{
    private readonly IHelpManualService _manual;

    public HelpController(IHelpManualService manual)
    {
        _manual = manual;
    }

    /// <summary>手册目录。</summary>
    [HttpGet]
    public IActionResult Index()
    {
        ViewData["Title"] = "操作手册";
        ViewData["BreadcrumbTitle"] = "帮助";
        ViewData["HelpDoc"] = HelpDocumentCatalog.DefaultDocId;
        return View(_manual.ResolveManualRoot() is null
            ? Array.Empty<(string Id, string Title)>()
            : HelpDocumentCatalog.TocEntries);
    }

    /// <summary>阅读指定章节。doc 为手册文件 Id（不含 .md）。</summary>
    [HttpGet]
    public IActionResult Topic(string? doc)
    {
        var docId = HelpDocumentCatalog.NormalizeDocId(doc);
        if (!_manual.TryLoadMarkdown(docId, out var markdown, out var title))
        {
            if (_manual.ResolveManualRoot() is null)
            {
                ViewData["Title"] = "帮助不可用";
                ViewData["BreadcrumbTitle"] = "帮助";
                return View("Unavailable");
            }

            return NotFound();
        }

        ViewData["Title"] = title;
        ViewData["BreadcrumbTitle"] = "帮助";
        ViewData["HelpDoc"] = docId;
        ViewData["DocId"] = docId;
        ViewData["HtmlContent"] = _manual.ToSafeHtml(markdown);
        return View();
    }
}
