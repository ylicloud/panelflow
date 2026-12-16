using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelFlow.Core.Models;
using PanelFlow.Core.Models.QuickQuote;
using PanelFlow.Core.Utilities;
using PanelFlow.Infrastructure.Data;
using PanelFlow.Infrastructure.Entities.QuickQuote;

namespace PanelFlow.Infrastructure.Services.QuickQuote;

public sealed partial class QuickQuoteDraftService
{
    public Task<DraftSummary> ReviewUnitsAsync(LoginUser user, DraftRevision revision,
        IReadOnlyList<DraftUnitEdit> edits, CancellationToken ct = default) =>
        WriteAsync(user, revision, async (db, batch, h) =>
        {
            if (h.CurrentStep != 3 || batch.State != "Reviewing") throw new DraftConflictException();
            var units = await ActiveUnits(db, h).ToDictionaryAsync(c => c.CabinetId, ct);
            var kept = edits.Where(e => e.Scope != "Exclude").ToArray();
            if (kept.Length == 0 || !units.Keys.Order().SequenceEqual(edits.Select(e => e.CabinetId).Order()) ||
                kept.Select(e => e.Name?.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != kept.Length)
                throw new ValidationException("请核对全部单元，正式柜名不能重复。");
            var retired = edits.Where(e => e.Scope == "Exclude").Select(e => e.CabinetId).ToArray();
            if (retired.Length > 0)
            {
                var allocations = db.Details.Where(d => d.DraftId == h.DraftId && retired.Contains(d.CabinetId));
                if (await allocations.AnyAsync(d => d.ReviewState == "Confirmed", ct))
                    throw new ValidationException("待移出的单元已有人工分配，请先核对明细并解除关联。");
                // 只解除机器建议。每个源行仍需明确重分配或给出排除原因。
                await allocations.ExecuteDeleteAsync(ct);
            }
            var before = units.Values.Select(u => new { u.CabinetId, u.ConfirmedName, u.Ktlx, u.SupplyScope, u.ScopeNote }).ToArray();
            foreach (var e in edits)
            {
                Validate(e);
                if (!BjbKtlxHelper.IsValid(e.Ktlx) || e.Scope is not ("Full" or "Parts" or "Assembly" or "Housing" or "Custom" or "Exclude") ||
                    e.Scope is "Custom" or "Exclude" && string.IsNullOrWhiteSpace(e.Note))
                    throw new ValidationException("请核对单元类别和供货范围，自定义范围或移出单元须有说明。");
                var unit = units[e.CabinetId];
                unit.ConfirmedName = e.Name.Trim();
                unit.Ktlx = e.Ktlx;
                unit.SupplyScope = e.Scope;
                unit.ScopeNote = e.Note;
                unit.ReviewState = e.Scope == "Exclude" ? "Retired" : "Confirmed";
            }
            h.ContentVersion++;
            Record(db, h, batch.Owner, "ReviewUnits", new { Before = before, After = edits });
            var pending = await CurrentDecisions(db, h).CountAsync(d => d.ReviewState == "Pending", ct);
            Step(h, pending == 0 ? (byte)5 : (byte)4, "Pending", new { Pending = pending });
        }, ct);

    public Task<DraftSummary> ReviewRowsAsync(LoginUser user, DraftRevision revision,
        IReadOnlyList<DraftRowEdit> edits, CancellationToken ct = default) =>
        WriteAsync(user, revision, async (db, batch, h) =>
        {
            if (h.CurrentStep is not (4 or 5) || h.State != "Editing") throw new DraftConflictException();
            if (edits.Count == 0)
            {
                if (h.CurrentStep != 4 || await CurrentDecisions(db, h).AnyAsync(d => d.ReviewState == "Pending", ct))
                    throw new ValidationException("仅第 4 步且没有待核对行时可不修改直接继续。");
                // 回退后仅复验并推进步骤，更新 RowVer，不改变清单内容版本。
                Record(db, h, batch.Owner, "ReviewRows", new { Pending = 0, After = edits });
                Step(h, 5, "Pending", new { Pending = 0 });
                return;
            }
            var ids = edits.Select(e => e.SourceRowId).Distinct().ToArray();
            if (ids.Length != edits.Count) throw new ValidationException("请提交不重复的原始行。");
            var decisions = await CurrentDecisions(db, h).Where(d => ids.Contains(d.SourceRowId))
                .ToDictionaryAsync(d => d.SourceRowId, ct);
            if (decisions.Count != ids.Length) throw new DraftConflictException();
            var cabinets = await ActiveUnits(db, h).Where(c => c.ReviewState == "Confirmed")
                .ToDictionaryAsync(c => c.CabinetId, ct);
            var details = await db.Details.Where(d => d.DraftId == h.DraftId && ids.Contains(d.SourceRowId)).ToListAsync(ct);
            var bySource = details.ToLookup(d => d.SourceRowId);
            var old = decisions.Values.Select(d => new { d.SourceRowId, d.Disposition, d.CorrectedJson, d.Reason }).ToArray();
            foreach (var e in edits)
            {
                Validate(e);
                DraftRules.Validate(e);
                var decision = decisions[e.SourceRowId];
                var existing = bySource[e.SourceRowId].ToDictionary(d => d.CabinetId);
                var first = true;
                foreach (var allocation in e.Allocations ?? [])
                {
                    if (!cabinets.TryGetValue(allocation.CabinetId, out var cabinet))
                        throw new ValidationException("分配目标不是本草稿的已确认单元。");
                    if (first) decision.GroupId = cabinet.GroupId;
                    if (decision.GroupId != cabinet.GroupId) throw new ValidationException("同一行不能跨项目组分摊。");
                    first = false;
                    if (!existing.Remove(cabinet.CabinetId, out var detail))
                    {
                        detail = new QqDetail { BatchId = h.BatchId, DraftId = h.DraftId,
                            CabinetId = cabinet.CabinetId, SourceRowId = decision.SourceRowId };
                        db.Details.Add(detail);
                    }
                    Fill(detail, e.Component!, allocation.Quantity, e.PurchaseFlag);
                }
                db.Details.RemoveRange(existing.Values);
                decision.DecisionSource = "User";
                decision.DecidedBy = batch.Owner;
                decision.DecidedAt = Now;
                decision.CorrectedJson = Json(e);
                decision.Disposition = e.Disposition;
                decision.Reason = e.Reason;
                decision.InputQty = e.Component?.Quantity;
                decision.Unit = e.Component?.Unit;
                decision.ExpectedUnits = e.ExpectedUnits;
                decision.QtyMode = e.QtyMode;
                decision.ReviewState = "Confirmed";
            }
            h.ContentVersion++;
            Record(db, h, batch.Owner, "ReviewRows", new { Before = old, After = edits });
            await db.SaveChangesAsync(ct);
            var affected = db.Sources.Where(r => ids.Contains(r.SourceRowId)).Select(r => r.SheetId);
            var sheets = await CurrentSheets(db, h.BatchId).Where(s => affected.Contains(s.SheetId)).ToArrayAsync(ct);
            var states = await (from r in db.Sources
                                join d in db.Decisions on r.SourceRowId equals d.SourceRowId
                                where affected.Contains(r.SheetId)
                                group d by r.SheetId into g
                                select new { Id = g.Key, Pending = g.Any(x => x.Disposition == "Pending"),
                                    Included = g.Any(x => x.Disposition == "Include") }).ToDictionaryAsync(s => s.Id, ct);
            foreach (var sheet in sheets)
            {
                var state = states[sheet.SheetId];
                sheet.Disposition = state.Pending ? "Pending" : state.Included ? "Include" : "Exclude";
                sheet.Reason = sheet.Disposition == "Exclude" ? "全页均为非明细或已逐行排除" : null;
            }
            var pending = await CurrentDecisions(db, h).CountAsync(d => d.ReviewState == "Pending", ct);
            Step(h, pending == 0 ? (byte)5 : (byte)4, "Pending", new { Pending = pending });
        }, ct);

    public Task<DraftSummary> ConfirmAsync(LoginUser user, DraftRevision revision, CancellationToken ct = default) =>
        WriteAsync(user, revision, async (db, batch, h) =>
        {
            if (batch.State != "Reviewing" || h.CurrentStep != 5 || h.State != "Editing" || batch.ComparisonsJson == null)
                throw new DraftConflictException();
            var files = await db.Files.Where(f => f.BatchId == batch.BatchId && f.IsCurrent).OrderBy(f => f.FileId).ToListAsync(ct);
            if (files.Count != batch.SelectedCount || files.Any(f => f.Disposition == "Pending" ||
                f.Disposition == "Include" && (f.ParseState != "Complete" || f.Sha256 == null)))
                throw new DraftRuleException("有文件未完成清点。");
            var sheets = await CurrentSheets(db, h.BatchId).ToListAsync(ct);
            var pages = sheets.ToLookup(s => s.FileId);
            var counts = await (from s in CurrentSheets(db, h.BatchId)
                                join r in db.Sources on s.SheetId equals r.SheetId
                                join d in db.Decisions on r.SourceRowId equals d.SourceRowId
                                group d by s.SheetId into g select new { Id = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Id, x => x.Count, ct);
            if (files.Any(f => f.Disposition == "Include" && f.SheetCount != pages[f.FileId].Count()) ||
                sheets.Any(s => s.NonEmptyCount != counts.GetValueOrDefault(s.SheetId)))
                throw new DraftRuleException("按文件、页清点的源行与处置记录不一致。");

            var units = await ActiveUnits(db, h).OrderBy(c => c.CabinetId).ToArrayAsync(ct);
            var decisions = await CurrentDecisions(db, h).OrderBy(d => d.SourceRowId).ToArrayAsync(ct);
            var details = await (from d in db.Details
                                 join a in CurrentDecisions(db, h) on d.SourceRowId equals a.SourceRowId
                                 orderby d.DetailId select d).ToArrayAsync(ct);
            var byRow = details.ToLookup(d => d.SourceRowId);
            var cabinets = units.ToDictionary(c => c.CabinetId);
            if (units.Length == 0 || units.Any(c => c.ReviewState != "Confirmed"))
                throw new DraftRuleException("需要至少一个有效单元，且所有单元均需确认。");
            var allocated = details.Select(d => d.CabinetId).ToHashSet();
            var unallocated = units.Where(c => c.SupplyScope != "Housing" && !allocated.Contains(c.CabinetId))
                .Select(c => c.ConfirmedName ?? c.OriginalCode ?? $"单元 {c.CabinetId}").ToArray();
            if (unallocated.Length > 0)
                throw new DraftRuleException($"以下非纯壳体单元尚未分配明细：{string.Join("、", unallocated)}。请核实或移出重复柜。");
            if (details.Length == 0) throw new DraftRuleException("需要至少一条纳入明细。");
            foreach (var row in decisions)
            {
                var assigned = byRow[row.SourceRowId].ToArray();
                if (row.ReviewState == "Pending" || row.Disposition == "Pending")
                    throw new DraftRuleException("仍有未核对的原始行。");
                if (row.Disposition != "Include")
                {
                    if (assigned.Length != 0 || string.IsNullOrWhiteSpace(row.Reason))
                        throw new DraftRuleException("非明细或排除行仍有分配或缺少原因。");
                    continue;
                }
                var edit = JsonSerializer.Deserialize<DraftRowEdit>(row.CorrectedJson ?? "null")
                    ?? throw new DraftRuleException("缺少人工决定。");
                DraftRules.Validate(edit);
                var p = edit.Component;
                if (p == null || edit.SourceRowId != row.SourceRowId || row.InputQty != p.Quantity || row.Unit != p.Unit ||
                    row.ExpectedUnits != edit.ExpectedUnits || row.QtyMode != edit.QtyMode ||
                    !assigned.Select(d => new DraftAllocation(d.CabinetId, d.Quantity)).OrderBy(a => a.CabinetId)
                        .SequenceEqual(edit.Allocations!.OrderBy(a => a.CabinetId)) ||
                    assigned.Any(d => !cabinets.TryGetValue(d.CabinetId, out var c) || c.GroupId != row.GroupId ||
                        d.ReviewState != "Confirmed" || d.PurchaseFlag != edit.PurchaseFlag || d.Unit != p.Unit ||
                        d.Name != p.Name || d.Spec != p.Spec || d.Manufacturer != p.Manufacturer || d.Remark != p.Remark ||
                        d.DeviceTag != p.Tag || d.Placement != p.Placement))
                    throw new DraftRuleException($"源行 {row.SourceRowId} 的分配与确认值不一致。");
            }
            var snapshot = new
            {
                Version = 1, h.DraftId, h.ContentVersion,
                Files = files.Select(f => new { f.FileId, f.FileVersion, f.Sha256, f.Disposition, f.Reason }),
                Units = units, Decisions = decisions, Details = details
            };
            h.ConfirmedVersion = h.ContentVersion;
            h.ConfirmedHash = Hash(Json(snapshot));
            h.ConfirmedAt = Now;
            h.ConfirmedBy = batch.Owner;
            h.State = "Confirmed";
            Record(db, h, batch.Owner, "Confirm", new { h.ConfirmedHash, Snapshot = snapshot });
            Step(h, 6, "Pending", new { Units = units.Length, Details = details.Length });
        }, ct);

    public Task<DraftSummary> ReopenAsync(LoginUser user, DraftRevision revision, byte step, string reason,
        CancellationToken ct = default) => WriteAsync(user, revision, (db, batch, h) =>
    {
        if (step is not (3 or 4) || step >= h.CurrentStep || string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            throw new ValidationException("请指定此前的核对步骤及回退原因。");
        Record(db, h, batch.Owner, "Reopen", new { Previous = h.CurrentStep, Target = step, h.ConfirmedHash }, reason);
        h.State = "Editing";
        h.ConfirmedVersion = null;
        h.ConfirmedHash = null;
        h.ConfirmedBy = null;
        h.ConfirmedAt = null;
        h.ContentVersion++;
        Step(h, step, "Pending", new { Reason = reason }, true);
        return Task.CompletedTask;
    }, ct);
}
