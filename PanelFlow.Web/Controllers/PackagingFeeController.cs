using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PanelFlow.Core.Services;
using PanelFlow.Infrastructure.Data;
using PanelFlow.Infrastructure.Entities;
using PanelFlow.Web.Filters;

namespace PanelFlow.Web.Controllers;

/// <summary>包装费费率库（BJD_BZB_NEW）维护。</summary>
[RoleAuthorize(RoleNames.Admin, RoleNames.Quoter, RoleNames.ProductionManager)]
public class PackagingFeeController : Controller
{
    private readonly ApplicationDbContext _db;

    public PackagingFeeController(ApplicationDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        ViewData["Title"] = "包装费";
        ViewData["BreadcrumbTitle"] = "包装费";

        List<BjdBzbNewItem> items;
        try
        {
            items = await _db.BjdBzbNewItems.AsNoTracking()
                .OrderBy(x => x.XH)
                .ToListAsync();
        }
        catch (Exception)
        {
            items = [];
            ViewBag.TableMissing = true;
        }

        return View(new PackagingFeeListViewModel { Items = items });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(int xh, decimal? zd, decimal? zg, decimal? jg)
    {
        var row = await _db.BjdBzbNewItems.FirstOrDefaultAsync(x => x.XH == xh);
        if (row == null)
        {
            TempData["ErrorMessage"] = $"未找到序号 {xh}";
            return RedirectToAction(nameof(Index));
        }

        row.ZD = zd;
        row.ZG = zg;
        row.JG = jg;
        await _db.SaveChangesAsync();
        TempData["SuccessMessage"] = $"已更新序号 {xh}";
        return RedirectToAction(nameof(Index));
    }
}

public class PackagingFeeListViewModel
{
    public List<BjdBzbNewItem> Items { get; set; } = [];
}
