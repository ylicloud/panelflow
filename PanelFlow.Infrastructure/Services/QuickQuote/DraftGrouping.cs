using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using PanelFlow.Core.Models;
using PanelFlow.Core.Models.QuickQuote;
using PanelFlow.Infrastructure.Entities.QuickQuote;

namespace PanelFlow.Infrastructure.Services.QuickQuote;

public sealed partial class QuickQuoteDraftService
{
    public Task<DraftSummary> AddUnitAsync(LoginUser user, DraftRevision revision, long groupId, string name,
        CancellationToken ct = default) => WriteAsync(user, revision, async (db, batch, h) =>
    {
        if (h.CurrentStep != 3 || string.IsNullOrWhiteSpace(name) || name.Length > 256 ||
            !await db.Groups.AnyAsync(g => g.DraftId == h.DraftId && g.GroupId == groupId, ct))
            throw new ValidationException("请在当前草稿的有效分组中添加单元。");
        db.Cabinets.Add(new QqCabinet
        {
            BatchId = batch.BatchId, DraftId = h.DraftId, GroupId = groupId, OriginalCode = name.Trim(),
            EvidenceJson = Json(new { Version = 1, Source = "User" })
        });
        h.ContentVersion++;
        Step(h, 3, "Pending", new { groupId }, true);
        Record(db, h, batch.Owner, "AddUnit", new { groupId, name });
    }, ct);

    /// <summary>结构核对阶段按原始行分单；target 为空时建新稿，否则合入同批的指定草稿。</summary>
    public async Task<DraftTransfer> MoveRowsAsync(LoginUser user, DraftRevision source, DraftRevision? target,
        IReadOnlyList<long> sourceRowIds, string groupName, CancellationToken ct = default)
    {
        var ids = sourceRowIds.Distinct().ToArray();
        if (ids.Length == 0 || ids.Length != sourceRowIds.Count || string.IsNullOrWhiteSpace(groupName) ||
            groupName.Length > 256 || source.DraftId == target?.DraftId)
            throw new ValidationException("请指定不重复的原始行、目标组名和不同的草稿。");
        QqHeader? destination = null;
        var result = await WriteAsync(user, source, async (db, batch, h) =>
        {
            if (h.CurrentStep != 3 || batch.State != "Reviewing") throw new DraftConflictException();
            if (target == null)
            {
                destination = new QqHeader { BatchId = batch.BatchId, DraftName = groupName.Trim(), CreatedAt = Now };
                db.Drafts.Add(destination);
                await db.SaveChangesAsync(ct);
            }
            else
            {
                destination = await db.Drafts.SingleOrDefaultAsync(d => d.DraftId == target.DraftId &&
                    d.BatchId == batch.BatchId && d.State == "Editing" && d.CurrentStep == 3, ct);
                if (destination == null || Summary(destination).Revision != target) throw new DraftConflictException();
            }
            var selected = await CurrentDecisions(db, h).Where(d => ids.Contains(d.SourceRowId))
                .AsNoTracking().ToArrayAsync(ct);
            if (selected.Length != ids.Length || selected.Any(d => d.DecisionSource != "Rule") ||
                selected.All(d => d.Disposition == "NonDetail"))
                throw new ValidationException("只能移动本稿尚未人工改写的原行，且须包含待核对明细。");
            var remaining = await CurrentDecisions(db, h).CountAsync(d => !ids.Contains(d.SourceRowId), ct);
            if (remaining == 0 && target == null) throw new ValidationException("拆分后原稿不能为空。");
            if (remaining != 0 && !await CurrentDecisions(db, h)
                .AnyAsync(d => !ids.Contains(d.SourceRowId) && d.Disposition != "NonDetail", ct))
                throw new ValidationException("原稿不能仅剩说明行，合并整稿时请包含所有原行。");

            var group = new QqGroup { BatchId = h.BatchId, DraftId = destination.DraftId,
                DisplayName = groupName.Trim(), Kind = "Project" };
            db.Groups.Add(group);
            var moving = db.Details.Where(d => d.DraftId == h.DraftId && ids.Contains(d.SourceRowId));
            var parts = await moving.AsNoTracking().ToArrayAsync(ct);
            var unitIds = parts.Select(p => p.CabinetId).Distinct().ToArray();
            var oldUnits = await ActiveUnits(db, h).Where(c => unitIds.Contains(c.CabinetId)).ToArrayAsync(ct);
            var replacements = oldUnits.ToDictionary(u => u.CabinetId, u => new QqCabinet
            {
                BatchId = h.BatchId, DraftId = destination.DraftId, GroupId = 0,
                SourceSheetId = u.SourceSheetId, OriginalCode = u.OriginalCode, Ktlx = u.Ktlx,
                EvidenceJson = Json(new { Version = 1, FromCabinet = u.CabinetId, u.SourceSheetId })
            });
            await db.SaveChangesAsync(ct);
            foreach (var unit in replacements.Values) unit.GroupId = group.GroupId;
            db.Cabinets.AddRange(replacements.Values);
            await moving.ExecuteDeleteAsync(ct);
            // 先解除旧分配，才可改变组合外键。原始行主键和原文不变。
            var moved = await db.Decisions.Where(d => d.DraftId == h.DraftId && ids.Contains(d.SourceRowId))
                .ExecuteUpdateAsync(u => u.SetProperty(d => d.DraftId, destination.DraftId)
                    .SetProperty(d => d.GroupId, group.GroupId), ct);
            if (moved != ids.Length) throw new DraftConflictException();
            var retained = await db.Details.Where(d => d.DraftId == h.DraftId && unitIds.Contains(d.CabinetId))
                .Select(d => d.CabinetId).Distinct().ToListAsync(ct);
            foreach (var unit in oldUnits.Where(u => !retained.Contains(u.CabinetId))) unit.ReviewState = "Retired";
            await db.SaveChangesAsync(ct);
            foreach (var part in parts)
            {
                part.DetailId = 0;
                part.DraftId = destination.DraftId;
                part.CabinetId = replacements[part.CabinetId].CabinetId;
            }
            db.Details.AddRange(parts);
            h.ContentVersion++;
            if (target != null) destination.ContentVersion++;
            if (remaining == 0) h.State = "Deleted";
            Step(h, 3, "Pending", new { Remaining = remaining }, true);
            Step(destination, 3, "Pending", new { Moved = moved }, true);
            var change = new { From = h.DraftId, To = destination.DraftId, RowIds = ids, groupName };
            Record(db, h, batch.Owner, "MoveOut", change);
            Record(db, destination, batch.Owner, "MoveIn", change);
        }, ct);
        return new(result, Summary(destination!));
    }
}
