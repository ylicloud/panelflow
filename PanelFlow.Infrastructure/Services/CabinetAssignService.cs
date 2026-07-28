using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PanelFlow.Core.Interfaces;
using PanelFlow.Core.Models;
using PanelFlow.Infrastructure.Data;
using PanelFlow.Infrastructure.Entities;

namespace PanelFlow.Infrastructure.Services;

public class CabinetAssignService : ICabinetAssignService
{
    private const int PurchaserJs = 3;
    private const int AssemblerJs = 5;
    private const int InspectorJs = 4;

    private readonly ApplicationDbContext _db;

    public CabinetAssignService(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<CabinetAssignViewDto?> GetAssignViewAsync(
        string fabh, string unitCode, CancellationToken cancellationToken = default)
    {
        var (f, u) = Normalize(fabh, unitCode);

        var quotation = await _db.BjfatQuotations.AsNoTracking()
            .Where(x => x.fabh == f)
            .Select(x => new { x.fabh, x.famc })
            .FirstOrDefaultAsync(cancellationToken);
        if (quotation == null) return null;

        var rows = await _db.BjbItems.AsNoTracking()
            .Where(x => x.fabh == f)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Wzdh = (x.x_wzdh ?? string.Empty).Trim(),
                Ggxh = (x.x_ggxh ?? string.Empty).Trim(),
                Sl = x.x_sl ?? 0m,
                Lx = x.x_lx ?? 0
            })
            .ToListAsync(cancellationToken);

        var head = rows.FirstOrDefault(r => r.Code == u);
        if (head == null) return null;

        var bjbItems = rows
            .Where(r => r.Lx == 11 && r.Code.StartsWith(u, StringComparison.Ordinal))
            .OrderBy(r => r.Code, StringComparer.Ordinal)
            .ToList();

        var existing = await _db.CabinetPurchaseAssigns.AsNoTracking()
            .Where(x => x.Fabh == f && x.UnitCode == u)
            .ToListAsync(cancellationToken);

        var existingByCode = existing.GroupBy(x => x.ItemCode)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var items = new List<CabinetAssignItemDto>(bjbItems.Count);
        var seenCodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in bjbItems)
        {
            seenCodes.Add(r.Code);
            existingByCode.TryGetValue(r.Code, out var snap);
            items.Add(new CabinetAssignItemDto
            {
                ItemCode = r.Code,
                ItemName = r.Name,
                ItemSpec = r.Ggxh,
                ItemWzdh = r.Wzdh,
                Quantity = r.Sl,
                PurchaserName = snap?.PurchaserName,
                IsOrphan = false
            });
        }

        foreach (var snap in existing)
        {
            if (seenCodes.Contains(snap.ItemCode)) continue;
            items.Add(new CabinetAssignItemDto
            {
                ItemCode = snap.ItemCode.Trim(),
                ItemName = snap.ItemName?.Trim() ?? string.Empty,
                ItemSpec = snap.ItemSpec?.Trim() ?? string.Empty,
                ItemWzdh = snap.ItemWzdh?.Trim() ?? string.Empty,
                Quantity = snap.Quantity,
                PurchaserName = snap.PurchaserName,
                IsOrphan = true
            });
        }

        var status = await _db.CabinetStatuses.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Fabh == f && x.UnitCode == u, cancellationToken);

        return new CabinetAssignViewDto
        {
            Fabh = f,
            UnitCode = u,
            CabinetName = head.Name,
            QuotationName = (quotation.famc ?? string.Empty).Trim(),
            AssignedAssembler = status?.AssignedAssembler,
            AssignedInspector = status?.AssignedInspector,
            Items = items,
            PurchaserCandidates = await LoadCandidatesAsync(PurchaserJs, cancellationToken),
            AssemblerCandidates = await LoadCandidatesAsync(AssemblerJs, cancellationToken),
            InspectorCandidates = await LoadCandidatesAsync(InspectorJs, cancellationToken)
        };
    }

    public async Task SaveAsync(
        CabinetAssignSaveRequest request, CabinetStatusActor actor,
        CancellationToken cancellationToken = default)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        var (f, u) = Normalize(request.Fabh, request.UnitCode);

        await using IDbContextTransaction tx = await _db.Database.BeginTransactionAsync(cancellationToken);

        var status = await _db.CabinetStatuses
            .FirstOrDefaultAsync(x => x.Fabh == f && x.UnitCode == u, cancellationToken);
        if (status == null)
        {
            status = new CabinetStatus
            {
                Fabh = f,
                UnitCode = u,
                CreatedAt = DateTime.Now
            };
            _db.CabinetStatuses.Add(status);
        }

        var oldAssembler = status.AssignedAssembler;
        var oldInspector = status.AssignedInspector;
        var newAssembler = string.IsNullOrWhiteSpace(request.AssignedAssembler) ? null : request.AssignedAssembler.Trim();
        var newInspector = string.IsNullOrWhiteSpace(request.AssignedInspector) ? null : request.AssignedInspector.Trim();
        status.AssignedAssembler = newAssembler;
        status.AssignedInspector = newInspector;

        if (!string.Equals(oldAssembler ?? string.Empty, newAssembler ?? string.Empty))
            AddLog(f, u, nameof(status.AssignedAssembler), oldAssembler, newAssembler, actor);
        if (!string.Equals(oldInspector ?? string.Empty, newInspector ?? string.Empty))
            AddLog(f, u, nameof(status.AssignedInspector), oldInspector, newInspector, actor);

        var oldPurchase = await _db.CabinetPurchaseAssigns
            .Where(x => x.Fabh == f && x.UnitCode == u)
            .ToListAsync(cancellationToken);
        if (oldPurchase.Count > 0)
            _db.CabinetPurchaseAssigns.RemoveRange(oldPurchase);

        var now = DateTime.Now;
        foreach (var row in request.PurchaseAssignments ?? new())
        {
            var code = (row.ItemCode ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(code)) continue;

            _db.CabinetPurchaseAssigns.Add(new CabinetPurchaseAssign
            {
                Fabh = f,
                UnitCode = u,
                ItemCode = code,
                ItemName = string.IsNullOrWhiteSpace(row.ItemName) ? null : row.ItemName.Trim(),
                ItemSpec = string.IsNullOrWhiteSpace(row.ItemSpec) ? null : row.ItemSpec.Trim(),
                ItemWzdh = string.IsNullOrWhiteSpace(row.ItemWzdh) ? null : row.ItemWzdh.Trim(),
                Quantity = row.Quantity,
                PurchaserName = string.IsNullOrWhiteSpace(row.PurchaserName) ? null : row.PurchaserName.Trim(),
                AssignedAt = now,
                AssignedBy = actor.UserName
            });
        }

        AddLog(f, u, "PurchaseAssignments", $"{oldPurchase.Count} rows",
            $"{request.PurchaseAssignments?.Count ?? 0} rows", actor);

        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task<List<(string PurchaserName, int ItemCount)>> GetPurchaserSummaryAsync(
        string fabh, string unitCode, CancellationToken cancellationToken = default)
    {
        var (f, u) = Normalize(fabh, unitCode);
        var raw = await _db.CabinetPurchaseAssigns.AsNoTracking()
            .Where(x => x.Fabh == f && x.UnitCode == u && x.PurchaserName != null)
            .GroupBy(x => x.PurchaserName!)
            .Select(g => new { Name = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return raw
            .Select(r => (r.Name, r.Count))
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<List<CabinetAssignItemDto>> GetPurchaserItemsAsync(
        string fabh, string unitCode, string purchaserName,
        CancellationToken cancellationToken = default)
    {
        var (f, u) = Normalize(fabh, unitCode);
        var p = (purchaserName ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(p)) return new List<CabinetAssignItemDto>();

        return await _db.CabinetPurchaseAssigns.AsNoTracking()
            .Where(x => x.Fabh == f && x.UnitCode == u && x.PurchaserName == p)
            .OrderBy(x => x.ItemCode)
            .Select(x => new CabinetAssignItemDto
            {
                ItemCode = x.ItemCode,
                ItemName = x.ItemName ?? string.Empty,
                ItemSpec = x.ItemSpec ?? string.Empty,
                ItemWzdh = x.ItemWzdh ?? string.Empty,
                Quantity = x.Quantity,
                PurchaserName = x.PurchaserName,
                IsOrphan = false
            })
            .ToListAsync(cancellationToken);
    }

    private async Task<List<AssignCandidateDto>> LoadCandidatesAsync(int js, CancellationToken ct)
    {
        return await _db.SysUsers.AsNoTracking()
            .Where(x => x.js == js && x.IsEnabled)
            .OrderBy(x => x.yhmcc)
            .Select(x => new AssignCandidateDto
            {
                UserName = x.yhmcc.Trim(),
                DisplayName = (x.yhname ?? string.Empty).Trim()
            })
            .ToListAsync(ct);
    }

    private void AddLog(string fabh, string unitCode, string field,
        string? oldVal, string? newVal, CabinetStatusActor actor)
    {
        _db.CabinetStatusLogs.Add(new CabinetStatusLog
        {
            Fabh = fabh,
            UnitCode = unitCode,
            FieldName = field,
            OldValue = oldVal,
            NewValue = newVal,
            Action = "Set",
            ChangedBy = actor.UserName,
            ChangedByRole = actor.RoleJs,
            ChangedAt = DateTime.Now
        });
    }

    private static (string, string) Normalize(string fabh, string unitCode)
    {
        var f = (fabh ?? string.Empty).Trim();
        var u = (unitCode ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(f)) throw new ArgumentException("报价单编号不能为空", nameof(fabh));
        if (string.IsNullOrEmpty(u)) throw new ArgumentException("柜编码不能为空", nameof(unitCode));
        return (f, u);
    }
}
