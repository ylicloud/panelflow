using Microsoft.EntityFrameworkCore;
using PanelFlow.Core.Interfaces;
using PanelFlow.Core.Models;
using PanelFlow.Infrastructure.Data;
using PanelFlow.Infrastructure.Entities;

namespace PanelFlow.Infrastructure.Services;

public class CabinetStatusService : ICabinetStatusService
{
    private readonly ApplicationDbContext _db;

    public CabinetStatusService(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<CabinetStatusDto> GetOrCreateAsync(
        string fabh, string unitCode, CancellationToken cancellationToken = default)
    {
        var (f, u) = Normalize(fabh, unitCode);
        var row = await LoadAsync(f, u, cancellationToken);
        if (row == null)
        {
            row = new CabinetStatus
            {
                Fabh = f,
                UnitCode = u,
                CreatedAt = DateTime.Now
            };
            _db.CabinetStatuses.Add(row);
            await _db.SaveChangesAsync(cancellationToken);
        }
        return ToDto(row);
    }

    public async Task<CabinetStatusDto> SetPurchaseAsync(
        string fabh, string unitCode, bool value, CabinetStatusActor actor,
        CancellationToken cancellationToken = default)
    {
        var (f, u) = Normalize(fabh, unitCode);
        var row = await LoadOrCreateTrackedAsync(f, u, cancellationToken);

        if (!value)
        {
            EnsureRevocableForPurchase(row);
        }

        var oldValue = row.PurchaseOrdered;
        var oldAt = row.PurchaseOrderedAt;
        var oldBy = row.PurchaseOrderedBy;

        row.PurchaseOrdered = value;
        row.PurchaseOrderedAt = value ? DateTime.Now : null;
        row.PurchaseOrderedBy = value ? actor.UserName : null;

        AddLog(row, nameof(row.PurchaseOrdered), oldValue.ToString(), value.ToString(),
            value ? "Set" : "Revoke", actor);

        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(row);
    }

    public async Task<CabinetStatusDto> SetArrivalCheckAsync(
        string fabh, string unitCode, bool value, CabinetStatusActor actor,
        CancellationToken cancellationToken = default)
    {
        var (f, u) = Normalize(fabh, unitCode);
        var row = await LoadOrCreateTrackedAsync(f, u, cancellationToken);

        if (value && !row.PurchaseOrdered)
            throw new InvalidOperationException("尚未下单采购，暂不能到货检验");

        if (!value)
        {
            EnsureRevocableForArrival(row);
        }

        var oldValue = row.ArrivalChecked;
        row.ArrivalChecked = value;
        row.ArrivalCheckedAt = value ? DateTime.Now : null;
        row.ArrivalCheckedBy = value ? actor.UserName : null;

        AddLog(row, nameof(row.ArrivalChecked), oldValue.ToString(), value.ToString(),
            value ? "Set" : "Revoke", actor);

        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(row);
    }

    public async Task<CabinetStatusDto> UpdateAssemblyProgressAsync(
        string fabh, string unitCode, int progress, string? note, CabinetStatusActor actor,
        CancellationToken cancellationToken = default)
    {
        var (f, u) = Normalize(fabh, unitCode);
        var row = await LoadOrCreateTrackedAsync(f, u, cancellationToken);

        if (!row.ArrivalChecked)
            throw new InvalidOperationException("元件尚未到货检验，暂不能装配");
        if (row.AssemblyDone)
            throw new InvalidOperationException("装配已完成，如需修改进度请先撤销装配完成");

        var clamped = Math.Clamp(progress, 0, 100);
        var oldProgress = row.AssemblyProgress;
        var oldNote = row.AssemblyNote;

        row.AssemblyProgress = clamped;
        row.AssemblyNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

        if (oldProgress != clamped)
            AddLog(row, nameof(row.AssemblyProgress), oldProgress.ToString(), clamped.ToString(),
                "Set", actor);
        if (!string.Equals(oldNote ?? string.Empty, row.AssemblyNote ?? string.Empty))
            AddLog(row, nameof(row.AssemblyNote), Trunc(oldNote), Trunc(row.AssemblyNote),
                "Set", actor);

        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(row);
    }

    public async Task<CabinetStatusDto> SetAssemblyDoneAsync(
        string fabh, string unitCode, bool value, CabinetStatusActor actor,
        CancellationToken cancellationToken = default)
    {
        var (f, u) = Normalize(fabh, unitCode);
        var row = await LoadOrCreateTrackedAsync(f, u, cancellationToken);

        if (value && !row.ArrivalChecked)
            throw new InvalidOperationException("元件尚未到货检验，暂不能装配完成");

        if (!value && row.QcDone)
            throw new InvalidOperationException("已质检完成，请先撤销质检完成再撤销装配完成");

        var oldValue = row.AssemblyDone;
        row.AssemblyDone = value;
        row.AssemblyDoneAt = value ? DateTime.Now : null;
        row.AssemblyDoneBy = value ? actor.UserName : null;
        if (value && row.AssemblyProgress < 100)
            row.AssemblyProgress = 100;

        AddLog(row, nameof(row.AssemblyDone), oldValue.ToString(), value.ToString(),
            value ? "Set" : "Revoke", actor);

        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(row);
    }

    public async Task<CabinetStatusDto> SetQcDoneAsync(
        string fabh, string unitCode, bool value, string? note, CabinetStatusActor actor,
        CancellationToken cancellationToken = default)
    {
        var (f, u) = Normalize(fabh, unitCode);
        var row = await LoadOrCreateTrackedAsync(f, u, cancellationToken);

        if (value && !row.AssemblyDone)
            throw new InvalidOperationException("装配未完成，暂不能质检完成");

        if (!value && row.ShipDone)
            throw new InvalidOperationException("已发货完成，请先撤销发货完成再撤销质检完成");

        var oldValue = row.QcDone;
        var oldNote = row.QcNote;
        row.QcDone = value;
        row.QcDoneAt = value ? DateTime.Now : null;
        row.QcDoneBy = value ? actor.UserName : null;
        row.QcNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

        AddLog(row, nameof(row.QcDone), oldValue.ToString(), value.ToString(),
            value ? "Set" : "Revoke", actor);
        if (!string.Equals(oldNote ?? string.Empty, row.QcNote ?? string.Empty))
            AddLog(row, nameof(row.QcNote), Trunc(oldNote), Trunc(row.QcNote),
                "Set", actor);

        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(row);
    }

    public async Task<CabinetStatusDto> SetShipAsync(
        string fabh, string unitCode, bool value, CabinetStatusActor actor,
        CancellationToken cancellationToken = default)
    {
        var (f, u) = Normalize(fabh, unitCode);
        var row = await LoadOrCreateTrackedAsync(f, u, cancellationToken);

        if (value && !row.QcDone)
            throw new InvalidOperationException("质检未完成，暂不能发货完成");

        var oldValue = row.ShipDone;
        row.ShipDone = value;
        row.ShipDoneAt = value ? DateTime.Now : null;
        row.ShipDoneBy = value ? actor.UserName : null;

        AddLog(row, nameof(row.ShipDone), oldValue.ToString(), value.ToString(),
            value ? "Set" : "Revoke", actor);

        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(row);
    }

    public async Task<List<CabinetStatusLogRow>> GetLogAsync(
        string fabh, string unitCode, CancellationToken cancellationToken = default)
    {
        var (f, u) = Normalize(fabh, unitCode);
        return await _db.CabinetStatusLogs.AsNoTracking()
            .Where(x => x.Fabh == f && x.UnitCode == u)
            .OrderByDescending(x => x.ChangedAt)
            .ThenByDescending(x => x.Id)
            .Select(x => new CabinetStatusLogRow
            {
                Id = x.Id,
                FieldName = x.FieldName,
                OldValue = x.OldValue,
                NewValue = x.NewValue,
                Action = x.Action,
                ChangedBy = x.ChangedBy,
                ChangedByRole = x.ChangedByRole,
                ChangedAt = x.ChangedAt,
                Note = x.Note
            })
            .ToListAsync(cancellationToken);
    }

    private async Task<CabinetStatus?> LoadAsync(
        string fabh, string unitCode, CancellationToken ct)
        => await _db.CabinetStatuses.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Fabh == fabh && x.UnitCode == unitCode, ct);

    private async Task<CabinetStatus> LoadOrCreateTrackedAsync(
        string fabh, string unitCode, CancellationToken ct)
    {
        var row = await _db.CabinetStatuses
            .FirstOrDefaultAsync(x => x.Fabh == fabh && x.UnitCode == unitCode, ct);
        if (row != null) return row;
        row = new CabinetStatus
        {
            Fabh = fabh,
            UnitCode = unitCode,
            CreatedAt = DateTime.Now
        };
        _db.CabinetStatuses.Add(row);
        return row;
    }

    private void AddLog(CabinetStatus row, string field, string? oldVal, string? newVal,
        string action, CabinetStatusActor actor)
    {
        _db.CabinetStatusLogs.Add(new CabinetStatusLog
        {
            Fabh = row.Fabh,
            UnitCode = row.UnitCode,
            FieldName = field,
            OldValue = oldVal,
            NewValue = newVal,
            Action = action,
            ChangedBy = actor.UserName,
            ChangedByRole = actor.RoleJs,
            ChangedAt = DateTime.Now
        });
    }

    private static void EnsureRevocableForPurchase(CabinetStatus row)
    {
        if (row.ArrivalChecked)
            throw new InvalidOperationException("已到货检验，请先撤销到货检验");
    }

    private static void EnsureRevocableForArrival(CabinetStatus row)
    {
        if (row.AssemblyDone)
            throw new InvalidOperationException("装配已完成，请先撤销装配完成");
        if (row.AssemblyProgress > 0)
            throw new InvalidOperationException("装配进度不为 0%，请先将装配进度调为 0% 再撤销到货检验");
    }

    private static (string, string) Normalize(string fabh, string unitCode)
    {
        var f = (fabh ?? string.Empty).Trim();
        var u = (unitCode ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(f)) throw new ArgumentException("报价单编号不能为空", nameof(fabh));
        if (string.IsNullOrEmpty(u)) throw new ArgumentException("柜编码不能为空", nameof(unitCode));
        return (f, u);
    }

    private static string? Trunc(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        return s.Length <= 200 ? s : s.Substring(0, 200);
    }

    private static CabinetStatusDto ToDto(CabinetStatus row)
    {
        var stage = DeriveStage(row);
        return new CabinetStatusDto
        {
            Fabh = row.Fabh.Trim(),
            UnitCode = row.UnitCode.Trim(),
            AssignedAssembler = row.AssignedAssembler,
            AssignedInspector = row.AssignedInspector,
            PurchaseOrdered = row.PurchaseOrdered,
            PurchaseOrderedAt = row.PurchaseOrderedAt,
            PurchaseOrderedBy = row.PurchaseOrderedBy,
            ArrivalChecked = row.ArrivalChecked,
            ArrivalCheckedAt = row.ArrivalCheckedAt,
            ArrivalCheckedBy = row.ArrivalCheckedBy,
            AssemblyProgress = row.AssemblyProgress,
            AssemblyNote = row.AssemblyNote,
            AssemblyDone = row.AssemblyDone,
            AssemblyDoneAt = row.AssemblyDoneAt,
            AssemblyDoneBy = row.AssemblyDoneBy,
            QcNote = row.QcNote,
            QcDone = row.QcDone,
            QcDoneAt = row.QcDoneAt,
            QcDoneBy = row.QcDoneBy,
            ShipDone = row.ShipDone,
            ShipDoneAt = row.ShipDoneAt,
            ShipDoneBy = row.ShipDoneBy,
            Stage = stage,
            StageText = StageText(stage)
        };
    }

    private static CabinetStage DeriveStage(CabinetStatus row)
    {
        if (row.ShipDone) return CabinetStage.Shipped;
        if (row.QcDone) return CabinetStage.WaitingShip;
        if (row.AssemblyDone) return CabinetStage.WaitingQc;
        if (row.AssemblyProgress > 0 && row.AssemblyProgress < 100) return CabinetStage.Assembling;
        if (row.ArrivalChecked) return CabinetStage.WaitingAssembly;
        if (row.PurchaseOrdered) return CabinetStage.WaitingArrivalCheck;
        return CabinetStage.WaitingPurchase;
    }

    private static string StageText(CabinetStage s) => s switch
    {
        CabinetStage.WaitingPurchase => "待下单采购",
        CabinetStage.WaitingArrivalCheck => "待到货检验",
        CabinetStage.WaitingAssembly => "待装配",
        CabinetStage.Assembling => "装配中",
        CabinetStage.WaitingQc => "待质检",
        CabinetStage.WaitingShip => "待发货",
        CabinetStage.Shipped => "已发货",
        _ => "—"
    };
}
