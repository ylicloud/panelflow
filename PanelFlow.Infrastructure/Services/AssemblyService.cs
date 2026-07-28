using Microsoft.EntityFrameworkCore;
using PanelFlow.Core.Interfaces;
using PanelFlow.Core.Models;
using PanelFlow.Infrastructure.Data;

namespace PanelFlow.Infrastructure.Services;

/// <summary>
/// 装配模块查询服务：从 BJB 表按柜级节点组装展示数据。
/// 柜级判定：x_bm 长度 = 4 且下面存在 x_lx=11 的元件明细。
/// </summary>
public class AssemblyService : IAssemblyService
{
    // 名字里包含以下任一关键字的 BJB 顶层节点，不视为柜，不出二维码标签。
    private static readonly string[] NonCabinetNameKeywords =
    {
        "侧板", "备件", "运费", "保费", "计算机", "安装费",
        "L1系统", "l1系统", "L2系统", "l2系统"
    };

    private readonly ApplicationDbContext _db;

    public AssemblyService(ApplicationDbContext db)
    {
        _db = db;
    }

    private static bool IsExcludedByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        foreach (var kw in NonCabinetNameKeywords)
        {
            if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public async Task<List<CabinetSummaryDto>> ListCabinetsAsync(string fabh)
    {
        var trimmedFabh = (fabh ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmedFabh)) return new List<CabinetSummaryDto>();

        var rows = await _db.BjbItems.AsNoTracking()
            .Where(x => x.fabh == trimmedFabh)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Lx = x.x_lx ?? 0,
                Qty = x.x_sl ?? 0m
            })
            .ToListAsync();

        var byPrefix = rows
            .Where(r => r.Code.Length >= 4 && r.Code != "0" && r.Code != "9999")
            .GroupBy(r => r.Code.Substring(0, 4))
            .ToDictionary(g => g.Key, g => g.ToList());

        var result = new List<CabinetSummaryDto>();
        foreach (var (prefix, group) in byPrefix.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var head = group.FirstOrDefault(r => r.Code.Length == 4);
            if (head == null) continue;
            if (IsExcludedByName(head.Name)) continue;

            var components = group.Where(r => r.Lx == 11).ToList();
            if (components.Count == 0) continue;

            result.Add(new CabinetSummaryDto
            {
                CabinetCode = head.Code,
                CabinetName = head.Name,
                ComponentRowCount = components.Count,
                ComponentTotalQty = components.Sum(c => c.Qty)
            });
        }

        return result;
    }

    public async Task<CabinetDetailDto?> GetCabinetDetailAsync(string fabh, string cabinetCode)
    {
        var trimmedFabh = (fabh ?? string.Empty).Trim();
        var trimmedCode = (cabinetCode ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmedFabh) || string.IsNullOrEmpty(trimmedCode))
            return null;

        var quotation = await _db.BjfatQuotations.AsNoTracking()
            .FirstOrDefaultAsync(x => x.fabh == trimmedFabh);
        if (quotation == null) return null;

        var rows = await _db.BjbItems.AsNoTracking()
            .Where(x => x.fabh == trimmedFabh)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Wzdh = (x.x_wzdh ?? string.Empty).Trim(),
                Ggxh = (x.x_ggxh ?? string.Empty).Trim(),
                Dw = (x.x_dw ?? string.Empty).Trim(),
                Sccj = (x.x_sccj ?? string.Empty).Trim(),
                Sl = x.x_sl ?? 0m,
                Lx = x.x_lx ?? 0
            })
            .ToListAsync();

        var head = rows.FirstOrDefault(r => r.Code == trimmedCode);
        if (head == null) return null;
        if (IsExcludedByName(head.Name)) return null;

        var components = rows
            .Where(r => r.Lx == 11 && r.Code.StartsWith(trimmedCode, StringComparison.Ordinal))
            .OrderBy(r => r.Code, StringComparer.Ordinal)
            .Select(r => new AssemblyComponentDto
            {
                Code = r.Code,
                PositionNo = r.Wzdh,
                Name = r.Name,
                Spec = r.Ggxh,
                Unit = r.Dw,
                Quantity = r.Sl,
                Manufacturer = r.Sccj
            })
            .ToList();

        return new CabinetDetailDto
        {
            Fabh = trimmedFabh,
            QuotationName = (quotation.famc ?? string.Empty).Trim(),
            CabinetCode = trimmedCode,
            CabinetName = head.Name,
            Components = components
        };
    }
}
