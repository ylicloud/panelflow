using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelFlow.Core.Interfaces;
using PanelFlow.Core.Models;
using PanelFlow.Core.Rules;
using PanelFlow.Core.Utilities;
using PanelFlow.Infrastructure.Data;
using PanelFlow.Infrastructure.Entities;

namespace PanelFlow.Infrastructure.Services;

public class PriceHistoryService : IPriceHistoryService
{
    /// <summary>最新价与均价偏离超过此比例时标记为异常（与填价页偏离检测口径一致）。</summary>
    private const decimal LastAvgDeviationRatio = 0.2m;
    /// <summary>询价发布相对历史 last_price 的大幅变价阈值。</summary>
    private const decimal LargeChangeRatio = 0.5m;
    private const int MaxUnitLength = 10;
    private const int MaxVendorLength = 100;

    private readonly ApplicationDbContext _db;
    private readonly IAuditLogService _auditLogService;

    public PriceHistoryService(ApplicationDbContext db, IAuditLogService auditLogService)
    {
        _db = db;
        _auditLogService = auditLogService;
    }

    public async Task<PriceHistoryListResult> ListHistoryAsync(
        string? keyword, bool onlySuspect, int page, int pageSize, string? sortBy = "ggxh", bool sortAsc = true)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 10, 100);

        var mapped = await LoadFilteredHistoryRowsAsync(keyword, onlySuspect, sortBy, sortAsc);

        var total = mapped.Count;
        var items = mapped
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        return new PriceHistoryListResult
        {
            Items = items,
            TotalCount = total,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<IReadOnlyList<PriceSourceRowDto>> GetSourceRowsAsync(string xWzdh)
    {
        var wzdh = (xWzdh ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(wzdh))
        {
            return [];
        }

        var exclusions = await LoadExclusionMapAsync();
        var fiveYearsAgo = DateTime.Now.AddYears(-5);

        // 有效来源 = 白名单 is_active=1（含已成立与人工纳入）
        var rawRows = await _db.Database.SqlQueryRaw<PriceSourceQueryRow>($@"
SELECT
    LTRIM(RTRIM(ISNULL(b.fabh, ''))) AS Fabh,
    LTRIM(RTRIM(ISNULL(b.x_bm, ''))) AS Xbm,
    LTRIM(RTRIM(ISNULL(b.x_mc, ''))) AS Xmc,
    LTRIM(RTRIM(ISNULL(b.x_ggxh, ''))) AS Xggxh,
    b.x_bj_dj AS XbjDj,
    b.x_sl AS Xsl,
    b.x_bjb_datetime AS XbjbDatetime,
    LTRIM(RTRIM(ISNULL(b.x_wzdh, ''))) AS Xwzdh,
    LTRIM(RTRIM(ISNULL(f.famc, ''))) AS Famc,
    f.dqzt AS Dqzt,
    LTRIM(RTRIM(ISNULL(s.source_type, ''))) AS SourceType
FROM BJB b
INNER JOIN BJFAT f ON LTRIM(RTRIM(b.fabh)) = LTRIM(RTRIM(f.fabh))
INNER JOIN STD_PRICE_SOURCE s ON LTRIM(RTRIM(b.fabh)) = LTRIM(RTRIM(s.fabh)) AND s.is_active = 1
WHERE b.x_lx = 11
  AND b.x_bj_dj > 0
  AND b.x_bjb_datetime IS NOT NULL
  AND b.x_bjb_datetime >= {{0}}
  AND LTRIM(RTRIM(ISNULL(b.x_wzdh, ''))) = {{1}}
ORDER BY b.x_bjb_datetime DESC, b.fabh DESC, b.x_bm", fiveYearsAgo, wzdh).ToListAsync();

        return rawRows.Select(r =>
        {
            var fabh = (r.Fabh ?? string.Empty).Trim();
            var isExcluded = IsExcluded(fabh, wzdh, exclusions);
            var (isSuspect, reason) = DetectSourceSuspect(r.XbjDj, r.Xsl);
            var sourceType = (r.SourceType ?? string.Empty).Trim();
            return new PriceSourceRowDto
            {
                fabh = fabh,
                famc = (r.Famc ?? string.Empty).Trim(),
                x_bm = (r.Xbm ?? string.Empty).Trim(),
                x_mc = (r.Xmc ?? string.Empty).Trim(),
                x_ggxh = (r.Xggxh ?? string.Empty).Trim(),
                x_bj_dj = r.XbjDj,
                x_sl = r.Xsl,
                x_bjb_datetime = r.XbjbDatetime,
                dqzt = r.Dqzt,
                IsInquiryPublish = string.Equals(sourceType, PriceSourceTypes.Manual, StringComparison.OrdinalIgnoreCase),
                IsExcluded = isExcluded,
                IsSuspect = isSuspect,
                SuspectReason = reason
            };
        }).ToList();
    }

    public async Task<(bool Success, string Message)> AddExclusionAsync(
        string fabh, string? xWzdh, string reason, string userName)
    {
        fabh = (fabh ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(fabh))
        {
            return (false, "方案编号不能为空");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return (false, "剔除理由不能为空");
        }

        var wzdh = string.IsNullOrWhiteSpace(xWzdh) ? null : xWzdh.Trim();
        var exclusions = await _db.StdPriceExclusions.ToListAsync();

        if (wzdh == null)
        {
            if (exclusions.Any(e => e.fabh.Trim().Equals(fabh, StringComparison.OrdinalIgnoreCase) && e.x_wzdh == null))
            {
                return (false, "该报价单已在整单剔除清单中");
            }

            var perWzdh = exclusions
                .Where(e => e.fabh.Trim().Equals(fabh, StringComparison.OrdinalIgnoreCase) && e.x_wzdh != null)
                .ToList();
            if (perWzdh.Count > 0)
            {
                _db.StdPriceExclusions.RemoveRange(perWzdh);
            }
        }
        else
        {
            if (exclusions.Any(e =>
                    e.fabh.Trim().Equals(fabh, StringComparison.OrdinalIgnoreCase) && e.x_wzdh == null))
            {
                return (false, "该报价单已整单剔除，请先恢复整单剔除后再按型号剔除");
            }

            if (exclusions.Any(e =>
                    e.fabh.Trim().Equals(fabh, StringComparison.OrdinalIgnoreCase)
                    && e.x_wzdh != null
                    && e.x_wzdh.Trim().Equals(wzdh, StringComparison.OrdinalIgnoreCase)))
            {
                return (false, "该来源已在剔除清单中");
            }
        }

        var entity = new StdPriceExclusion
        {
            fabh = fabh,
            x_wzdh = wzdh,
            reason = reason.Trim(),
            created_by = userName,
            created_at = DateTime.Now
        };

        _db.StdPriceExclusions.Add(entity);
        await _db.SaveChangesAsync();

        await _auditLogService.WriteAsync(new AuditLogEntry
        {
            ActionType = "AddPriceExclusion",
            Module = "PriceHistory",
            EntityName = "STD_PRICE_EXCLUSION",
            EntityId = entity.Id.ToString(),
            UserName = userName,
            IsSuccess = true,
            AfterData = JsonSerializer.Serialize(new { fabh, x_wzdh = wzdh, reason = entity.reason })
        });

        return (true, wzdh == null ? "已整单剔除" : "已剔除该型号来源");
    }

    public async Task<(bool Success, string Message)> RemoveExclusionAsync(int id, string userName)
    {
        var entity = await _db.StdPriceExclusions.FirstOrDefaultAsync(x => x.Id == id);
        if (entity == null)
        {
            return (false, "剔除记录不存在");
        }

        var before = JsonSerializer.Serialize(new
        {
            entity.fabh,
            entity.x_wzdh,
            entity.reason
        });

        _db.StdPriceExclusions.Remove(entity);
        await _db.SaveChangesAsync();

        await _auditLogService.WriteAsync(new AuditLogEntry
        {
            ActionType = "RemovePriceExclusion",
            Module = "PriceHistory",
            EntityName = "STD_PRICE_EXCLUSION",
            EntityId = id.ToString(),
            UserName = userName,
            IsSuccess = true,
            BeforeData = before
        });

        return (true, "已恢复该来源");
    }

    public async Task<IReadOnlyList<PriceExclusionDto>> ListExclusionsAsync()
    {
        var items = await _db.StdPriceExclusions
            .AsNoTracking()
            .OrderByDescending(x => x.created_at)
            .ThenBy(x => x.fabh)
            .ToListAsync();

        return items.Select(e => new PriceExclusionDto
        {
            Id = e.Id,
            fabh = e.fabh.Trim(),
            x_wzdh = e.x_wzdh?.Trim(),
            reason = e.reason?.Trim(),
            created_by = e.created_by?.Trim(),
            created_at = e.created_at,
            IsWholeQuotation = string.IsNullOrWhiteSpace(e.x_wzdh)
        }).ToList();
    }

    public async Task<(bool Success, string Message)> RefreshHistoryAsync(string userName)
    {
        var previousTimeout = _db.Database.GetCommandTimeout();
        try
        {
            _db.Database.SetCommandTimeout(300);
            await _db.Database.ExecuteSqlRawAsync("EXEC [dbo].[SP_RefreshPriceHistory]");

            await _auditLogService.WriteAsync(new AuditLogEntry
            {
                ActionType = "RefreshPriceHistory",
                Module = "PriceHistory",
                EntityName = "STD_PRICE_HISTORY",
                UserName = userName,
                IsSuccess = true,
                AfterData = JsonSerializer.Serialize(new { refreshedAt = DateTime.Now })
            });

            return (true, "历史价格已重新生成");
        }
        catch (Exception ex)
        {
            await _auditLogService.WriteAsync(new AuditLogEntry
            {
                ActionType = "RefreshPriceHistory",
                Module = "PriceHistory",
                EntityName = "STD_PRICE_HISTORY",
                UserName = userName,
                IsSuccess = false,
                ErrorMessage = ex.Message
            });

            return (false, $"重新生成失败：{ex.Message}");
        }
        finally
        {
            _db.Database.SetCommandTimeout(previousTimeout);
        }
    }

    public async Task<(bool Success, string Message)> UpdateAttributesAsync(
        IReadOnlyList<PriceHistoryAttributeUpdateItem> items, string userName)
    {
        if (items == null || items.Count == 0)
        {
            return (false, "没有要保存的数据");
        }

        var ids = items.Select(x => x.Id).Distinct().ToList();
        var entities = await _db.StdPriceHistories
            .Where(h => ids.Contains(h.Id))
            .ToListAsync();

        if (entities.Count == 0)
        {
            return (false, "记录不存在");
        }

        var entityMap = entities.ToDictionary(x => x.Id);
        var changes = new List<object>();

        foreach (var item in items)
        {
            if (!entityMap.TryGetValue(item.Id, out var entity))
            {
                continue;
            }

            var (dw, dwErr) = NormalizeOptionalField(item.x_dw, MaxUnitLength, "单位");
            if (dwErr != null)
            {
                return (false, dwErr);
            }

            var (sccj, sccjErr) = NormalizeOptionalField(item.x_sccj, MaxVendorLength, "厂商");
            if (sccjErr != null)
            {
                return (false, sccjErr);
            }

            var before = new { entity.x_dw, entity.x_sccj };
            entity.x_dw = dw;
            entity.x_sccj = sccj;
            entity.updated_at = DateTime.Now;
            changes.Add(new
            {
                entity.Id,
                entity.x_wzdh,
                before,
                after = new { entity.x_dw, entity.x_sccj }
            });
        }

        if (changes.Count == 0)
        {
            return (false, "没有有效的更新项");
        }

        await _db.SaveChangesAsync();

        await _auditLogService.WriteAsync(new AuditLogEntry
        {
            ActionType = "UpdatePriceHistoryAttributes",
            Module = "PriceHistory",
            EntityName = "STD_PRICE_HISTORY",
            UserName = userName,
            IsSuccess = true,
            AfterData = JsonSerializer.Serialize(changes)
        });

        return (true, $"已保存 {changes.Count} 条");
    }

    public async Task<(bool Success, string Message, int AffectedCount)> BatchUpdateAttributesAsync(
        PriceHistoryBatchUpdateRequest request, string userName)
    {
        request ??= new PriceHistoryBatchUpdateRequest();

        var hasDw = request.x_dw != null;
        var hasSccj = request.x_sccj != null;
        if (!hasDw && !hasSccj)
        {
            return (false, "请至少填写单位或厂商", 0);
        }

        string? newDw = null;
        string? newSccj = null;

        if (hasDw)
        {
            var (dw, dwErr) = NormalizeOptionalField(request.x_dw, MaxUnitLength, "单位");
            if (dwErr != null)
            {
                return (false, dwErr, 0);
            }

            newDw = dw;
        }

        if (hasSccj)
        {
            var (sccj, sccjErr) = NormalizeOptionalField(request.x_sccj, MaxVendorLength, "厂商");
            if (sccjErr != null)
            {
                return (false, sccjErr, 0);
            }

            newSccj = sccj;
        }

        var matched = await LoadFilteredHistoryRowsAsync(request.Keyword, request.OnlySuspect);
        if (matched.Count == 0)
        {
            return (false, "当前筛选条件下没有匹配记录", 0);
        }

        var ids = matched.Select(x => x.Id).ToList();
        var entities = await _db.StdPriceHistories
            .Where(h => ids.Contains(h.Id))
            .ToListAsync();

        var now = DateTime.Now;
        foreach (var entity in entities)
        {
            if (hasDw)
            {
                entity.x_dw = newDw;
            }

            if (hasSccj)
            {
                entity.x_sccj = newSccj;
            }

            entity.updated_at = now;
        }

        await _db.SaveChangesAsync();

        await _auditLogService.WriteAsync(new AuditLogEntry
        {
            ActionType = "BatchUpdatePriceHistoryAttributes",
            Module = "PriceHistory",
            EntityName = "STD_PRICE_HISTORY",
            UserName = userName,
            IsSuccess = true,
            AfterData = JsonSerializer.Serialize(new
            {
                request.Keyword,
                request.OnlySuspect,
                x_dw = newDw,
                x_sccj = newSccj,
                affectedCount = entities.Count
            })
        });

        return (true, $"已批量更新 {entities.Count} 条", entities.Count);
    }

    public async Task<(bool Success, string Message, PublishPriceToHistoryPreview? Preview)> PreviewPublishFromQuotationAsync(
        string fabh)
    {
        var (ok, message, preview, _) = await BuildPublishPlanAsync(fabh);
        return (ok, message, preview);
    }

    public async Task<PriceSourceMembershipDto> GetSourceMembershipAsync(string fabh)
    {
        fabh = (fabh ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(fabh))
        {
            return new PriceSourceMembershipDto();
        }

        var row = await _db.StdPriceSources.AsNoTracking()
            .FirstOrDefaultAsync(s => s.fabh == fabh);
        if (row == null || !row.is_active)
        {
            return new PriceSourceMembershipDto { fabh = fabh, IsIncluded = false };
        }

        return new PriceSourceMembershipDto
        {
            fabh = fabh,
            IsIncluded = true,
            SourceType = row.source_type,
            AddedAt = row.added_at
        };
    }

    public async Task<IReadOnlyList<PriceSourceListItemDto>> ListActiveSourcesAsync(string? keyword, int take = 200)
    {
        take = Math.Clamp(take, 1, 500);
        var query = from s in _db.StdPriceSources.AsNoTracking()
                    join q in _db.BjfatQuotations.AsNoTracking() on s.fabh equals q.fabh into qj
                    from q in qj.DefaultIfEmpty()
                    where s.is_active
                    select new { s, q };

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            query = query.Where(x =>
                x.s.fabh.Contains(kw)
                || (x.q != null && x.q.famc != null && x.q.famc.Contains(kw))
                || (x.q != null && x.q.bjr != null && x.q.bjr.Contains(kw))
                || x.s.source_type.Contains(kw));
        }

        var rows = await query
            .OrderByDescending(x => x.s.updated_at)
            .Take(take)
            .ToListAsync();

        return rows.Select(x => new PriceSourceListItemDto
        {
            fabh = x.s.fabh.Trim(),
            famc = x.q?.famc?.Trim(),
            bjr = x.q?.bjr?.Trim(),
            dqzt = x.q?.dqzt ?? 0,
            source_type = x.s.source_type,
            is_active = x.s.is_active,
            added_by = x.s.added_by?.Trim(),
            added_at = x.s.added_at,
            updated_at = x.s.updated_at
        }).ToList();
    }

    public async Task<PublishPriceToHistoryResult> IncludeSourceAndRefreshAsync(
        string fabh, string userName, bool confirmLargeChanges)
    {
        var (ok, message, preview, _) = await BuildPublishPlanAsync(fabh);
        if (!ok || preview == null)
        {
            return new PublishPriceToHistoryResult { Success = false, Message = message };
        }

        if (preview.RequiresLargeChangeConfirm && !confirmLargeChanges)
        {
            return new PublishPriceToHistoryResult
            {
                Success = false,
                Message = $"有 {preview.LargeChanges.Count} 个元件相对历史最新价变动超过 50%，请确认后再纳入",
                InsertCount = preview.InsertCount,
                UpdateCount = preview.UpdateCount,
                ZeroPriceSkipped = preview.ZeroPriceSkipped,
                NoSpecSkipped = preview.NoSpecSkipped,
                ConflictFingerprintCount = preview.ConflictFingerprintCount,
                RequiresLargeChangeConfirm = true,
                LargeChanges = preview.LargeChanges
            };
        }

        fabh = fabh.Trim();
        var quotation = await _db.BjfatQuotations.AsNoTracking()
            .FirstOrDefaultAsync(q => q.fabh == fabh);
        if (quotation == null)
        {
            return new PublishPriceToHistoryResult { Success = false, Message = "报价单不存在" };
        }

        var sourceType = QuotationEditRules.IsEstablished(quotation.dqzt)
            ? PriceSourceTypes.Established
            : PriceSourceTypes.Manual;
        var now = DateTime.Now;
        var existing = await _db.StdPriceSources.FirstOrDefaultAsync(s => s.fabh == fabh);
        if (existing == null)
        {
            _db.StdPriceSources.Add(new StdPriceSource
            {
                fabh = fabh,
                source_type = sourceType,
                is_active = true,
                added_by = userName,
                added_at = now,
                updated_at = now
            });
        }
        else
        {
            existing.is_active = true;
            existing.source_type = sourceType;
            existing.updated_at = now;
            if (string.IsNullOrWhiteSpace(existing.added_by))
            {
                existing.added_by = userName;
            }
        }

        await _db.SaveChangesAsync();

        await _auditLogService.WriteAsync(new AuditLogEntry
        {
            ActionType = "IncludePriceSource",
            Module = "PriceHistory",
            EntityName = "STD_PRICE_SOURCE",
            EntityId = fabh,
            UserName = userName,
            IsSuccess = true,
            AfterData = JsonSerializer.Serialize(new
            {
                fabh,
                sourceType,
                preview.InsertCount,
                preview.UpdateCount,
                preview.ZeroPriceSkipped,
                largeChangeCount = preview.LargeChanges.Count
            })
        });

        var (refreshOk, refreshMsg) = await RefreshHistoryAsync(userName);
        if (!refreshOk)
        {
            return new PublishPriceToHistoryResult
            {
                Success = false,
                Message = $"已纳入白名单，但刷新历史价格失败：{refreshMsg}",
                InsertCount = preview.InsertCount,
                UpdateCount = preview.UpdateCount,
                ZeroPriceSkipped = preview.ZeroPriceSkipped,
                NoSpecSkipped = preview.NoSpecSkipped,
                ConflictFingerprintCount = preview.ConflictFingerprintCount
            };
        }

        return new PublishPriceToHistoryResult
        {
            Success = true,
            Message = $"已纳入历史来源并刷新价格：将贡献约 {preview.PublishCandidateCount} 个型号"
                      + (preview.ZeroPriceSkipped > 0 ? $"（跳过 0 价明细 {preview.ZeroPriceSkipped} 行）" : string.Empty),
            InsertCount = preview.InsertCount,
            UpdateCount = preview.UpdateCount,
            ZeroPriceSkipped = preview.ZeroPriceSkipped,
            NoSpecSkipped = preview.NoSpecSkipped,
            ConflictFingerprintCount = preview.ConflictFingerprintCount,
            LargeChanges = preview.LargeChanges
        };
    }

    public async Task<PublishPriceToHistoryResult> ExcludeSourceAndRefreshAsync(string fabh, string userName)
    {
        fabh = (fabh ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(fabh))
        {
            return new PublishPriceToHistoryResult { Success = false, Message = "报价单编号不能为空" };
        }

        var existing = await _db.StdPriceSources.FirstOrDefaultAsync(s => s.fabh == fabh);
        if (existing == null || !existing.is_active)
        {
            return new PublishPriceToHistoryResult
            {
                Success = true,
                Message = "该报价单不在有效历史来源中"
            };
        }

        existing.is_active = false;
        existing.updated_at = DateTime.Now;
        await _db.SaveChangesAsync();

        await _auditLogService.WriteAsync(new AuditLogEntry
        {
            ActionType = "ExcludePriceSource",
            Module = "PriceHistory",
            EntityName = "STD_PRICE_SOURCE",
            EntityId = fabh,
            UserName = userName,
            IsSuccess = true,
            AfterData = JsonSerializer.Serialize(new { fabh, is_active = false })
        });

        var (refreshOk, refreshMsg) = await RefreshHistoryAsync(userName);
        if (!refreshOk)
        {
            return new PublishPriceToHistoryResult
            {
                Success = false,
                Message = $"已移出白名单，但刷新历史价格失败：{refreshMsg}"
            };
        }

        return new PublishPriceToHistoryResult
        {
            Success = true,
            Message = "已移出历史来源并重新生成历史价格"
        };
    }

    private async Task<(bool Success, string Message, PublishPriceToHistoryPreview? Preview, List<PublishCandidate> Candidates)>
        BuildPublishPlanAsync(string fabh)
    {
        fabh = (fabh ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(fabh))
        {
            return (false, "报价单编号不能为空", null, []);
        }

        var quotation = await _db.BjfatQuotations.AsNoTracking()
            .FirstOrDefaultAsync(q => q.fabh == fabh);
        if (quotation == null)
        {
            return (false, "报价单不存在", null, []);
        }

        var components = await _db.BjbItems.AsNoTracking()
            .Where(x => x.fabh == fabh && x.x_lx == 11)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Mc = (x.x_mc ?? string.Empty).Trim(),
                Dw = (x.x_dw ?? string.Empty).Trim(),
                Sccj = (x.x_sccj ?? string.Empty).Trim(),
                Wzdh = (x.x_wzdh ?? string.Empty).Trim(),
                Price = x.x_bj_dj ?? 0m,
                Datetime = x.x_bjb_datetime
            })
            .ToListAsync();

        var l3 = components.Where(x => x.Code.Length == 12).ToList();
        var zeroSkipped = l3.Count(x => x.Price <= 0);
        var noSpecSkipped = l3.Count(x => x.Price > 0 && string.IsNullOrWhiteSpace(x.Spec));

        var priced = l3
            .Where(x => x.Price > 0 && !string.IsNullOrWhiteSpace(x.Spec))
            .Select(x => new
            {
                x.Code,
                x.Spec,
                x.Mc,
                x.Dw,
                x.Sccj,
                x.Price,
                x.Datetime,
                Wzdh = string.IsNullOrWhiteSpace(x.Wzdh) ? SpecNormalizer.Normalize(x.Spec) : x.Wzdh
            })
            .Where(x => !string.IsNullOrEmpty(x.Wzdh))
            .ToList();

        var grouped = priced
            .GroupBy(x => x.Wzdh, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var conflictCount = grouped.Count(g =>
            g.Select(x => x.Price).Distinct().Count() > 1);

        var candidates = grouped
            .Select(g =>
            {
                var best = g
                    .OrderByDescending(x => x.Datetime ?? DateTime.MinValue)
                    .ThenByDescending(x => x.Code, StringComparer.Ordinal)
                    .First();
                return new PublishCandidate(
                    g.Key,
                    best.Spec,
                    best.Mc,
                    string.IsNullOrWhiteSpace(best.Dw) ? null : best.Dw,
                    string.IsNullOrWhiteSpace(best.Sccj) ? null : best.Sccj,
                    best.Price);
            })
            .ToList();

        var wzdhKeys = candidates.Select(c => c.Wzdh).ToList();
        var historyRows = wzdhKeys.Count == 0
            ? []
            : await _db.StdPriceHistories.AsNoTracking()
                .Where(h => wzdhKeys.Contains(h.x_wzdh))
                .ToListAsync();

        var historyMap = new Dictionary<string, StdPriceHistory>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in historyRows)
        {
            var key = (h.x_wzdh ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(key))
            {
                historyMap[key] = h;
            }
        }

        var insertCount = 0;
        var updateCount = 0;
        var largeChanges = new List<PublishPriceLargeChangeItem>();

        foreach (var c in candidates)
        {
            if (!historyMap.TryGetValue(c.Wzdh, out var hist) || hist.last_price <= 0)
            {
                insertCount++;
                continue;
            }

            updateCount++;
            var histPrice = hist.last_price;
            if (c.Price > 0 && histPrice > 0
                && Math.Abs(c.Price - histPrice) / histPrice > LargeChangeRatio)
            {
                largeChanges.Add(new PublishPriceLargeChangeItem
                {
                    x_wzdh = c.Wzdh,
                    x_mc = c.Mc,
                    x_ggxh = c.Ggxh,
                    HistoryLastPrice = histPrice,
                    HistoryLastFabh = hist.last_fabh?.Trim(),
                    HistoryLastDate = hist.last_date,
                    CurrentPrice = c.Price,
                    ChangePercent = Math.Round((c.Price - histPrice) / histPrice * 100m, 1)
                });
            }
        }

        largeChanges = largeChanges
            .OrderByDescending(x => Math.Abs(x.ChangePercent))
            .ThenBy(x => x.x_mc ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var preview = new PublishPriceToHistoryPreview
        {
            InsertCount = insertCount,
            UpdateCount = updateCount,
            ZeroPriceSkipped = zeroSkipped,
            NoSpecSkipped = noSpecSkipped,
            ConflictFingerprintCount = conflictCount,
            PublishCandidateCount = candidates.Count,
            RequiresLargeChangeConfirm = largeChanges.Count > 0,
            LargeChanges = largeChanges
        };

        return (true, "ok", preview, candidates);
    }

    private sealed record PublishCandidate(
        string Wzdh,
        string? Ggxh,
        string? Mc,
        string? Dw,
        string? Sccj,
        decimal Price);

    private async Task<List<PriceHistoryRowDto>> LoadFilteredHistoryRowsAsync(
        string? keyword, bool onlySuspect, string? sortBy = null, bool sortAsc = true)
    {
        var query = _db.StdPriceHistories.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            query = query.Where(h =>
                h.x_wzdh.Contains(kw) ||
                (h.ggxh != null && h.ggxh.Contains(kw)) ||
                (h.x_mc != null && h.x_mc.Contains(kw)) ||
                (h.x_dw != null && h.x_dw.Contains(kw)) ||
                (h.x_sccj != null && h.x_sccj.Contains(kw)) ||
                (h.last_fabh != null && h.last_fabh.Contains(kw)));
        }

        var allRows = await query.ToListAsync();
        var mapped = allRows.Select(ToHistoryRowDto).ToList();

        if (onlySuspect)
        {
            mapped = mapped.Where(x => x.IsSuspect).ToList();
        }

        if (sortBy != null)
        {
            mapped = ApplySort(mapped, sortBy, sortAsc);
        }

        return mapped;
    }

    private static (string? Value, string? Error) NormalizeOptionalField(
        string? value, int maxLength, string fieldLabel)
    {
        if (value == null)
        {
            return (null, null);
        }

        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            return (null, null);
        }

        if (trimmed.Length > maxLength)
        {
            return (null, $"{fieldLabel}不能超过 {maxLength} 个字符");
        }

        return (trimmed, null);
    }

    private async Task<List<StdPriceExclusion>> LoadExclusionMapAsync()
    {
        return await _db.StdPriceExclusions.AsNoTracking().ToListAsync();
    }

    private static bool IsExcluded(string fabh, string wzdh, List<StdPriceExclusion> exclusions)
    {
        foreach (var e in exclusions)
        {
            if (!e.fabh.Trim().Equals(fabh, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (e.x_wzdh == null)
            {
                return true;
            }

            if (e.x_wzdh.Trim().Equals(wzdh, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private PriceHistoryRowDto ToHistoryRowDto(StdPriceHistory h)
    {
        var dto = new PriceHistoryRowDto
        {
            Id = h.Id,
            x_wzdh = h.x_wzdh.Trim(),
            ggxh = h.ggxh?.Trim(),
            x_mc = h.x_mc?.Trim(),
            x_dw = h.x_dw?.Trim(),
            x_sccj = h.x_sccj?.Trim(),
            last_price = h.last_price,
            last_fabh = h.last_fabh?.Trim(),
            last_date = h.last_date,
            avg_price = h.avg_price,
            avg_count = h.avg_count,
            min_price = h.min_price,
            max_price = h.max_price,
            updated_at = h.updated_at
        };

        dto.DeviationPercent = ComputeDeviationPercent(dto.last_price, dto.avg_price);
        var (isSuspect, reason) = DetectHistorySuspect(dto.last_price, dto.avg_price);
        dto.IsSuspect = isSuspect;
        dto.SuspectReason = reason;
        return dto;
    }

    private static decimal? ComputeDeviationPercent(decimal lastPrice, decimal? avgPrice)
    {
        if (avgPrice is null or <= 0)
        {
            return null;
        }

        return Math.Round((lastPrice - avgPrice.Value) / avgPrice.Value * 100m, 1);
    }

    private static List<PriceHistoryRowDto> ApplySort(
        List<PriceHistoryRowDto> items, string? sortBy, bool sortAsc)
    {
        var key = (sortBy ?? "ggxh").Trim().ToLowerInvariant();
        IEnumerable<PriceHistoryRowDto> sorted = key switch
        {
            "x_mc" => sortAsc
                ? items.OrderBy(x => x.x_mc ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                : items.OrderByDescending(x => x.x_mc ?? string.Empty, StringComparer.OrdinalIgnoreCase),
            "last_price" => sortAsc
                ? items.OrderBy(x => x.last_price)
                : items.OrderByDescending(x => x.last_price),
            "avg_price" => sortAsc
                ? items.OrderBy(x => x.avg_price ?? decimal.MaxValue)
                : items.OrderByDescending(x => x.avg_price ?? decimal.MinValue),
            "min_price" => sortAsc
                ? items.OrderBy(x => x.min_price ?? decimal.MaxValue)
                : items.OrderByDescending(x => x.min_price ?? decimal.MinValue),
            "max_price" => sortAsc
                ? items.OrderBy(x => x.max_price ?? decimal.MaxValue)
                : items.OrderByDescending(x => x.max_price ?? decimal.MinValue),
            "avg_count" => sortAsc
                ? items.OrderBy(x => x.avg_count)
                : items.OrderByDescending(x => x.avg_count),
            "deviation" => sortAsc
                ? items.OrderBy(x => x.DeviationPercent ?? decimal.MaxValue)
                : items.OrderByDescending(x => x.DeviationPercent ?? decimal.MinValue),
            "last_fabh" => sortAsc
                ? items.OrderBy(x => x.last_fabh ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                : items.OrderByDescending(x => x.last_fabh ?? string.Empty, StringComparer.OrdinalIgnoreCase),
            "last_date" => sortAsc
                ? items.OrderBy(x => x.last_date ?? DateTime.MinValue)
                : items.OrderByDescending(x => x.last_date ?? DateTime.MinValue),
            "x_dw" => sortAsc
                ? items.OrderBy(x => x.x_dw ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                : items.OrderByDescending(x => x.x_dw ?? string.Empty, StringComparer.OrdinalIgnoreCase),
            "x_sccj" => sortAsc
                ? items.OrderBy(x => x.x_sccj ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                : items.OrderByDescending(x => x.x_sccj ?? string.Empty, StringComparer.OrdinalIgnoreCase),
            _ => sortAsc
                ? items.OrderBy(x => x.ggxh ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                : items.OrderByDescending(x => x.ggxh ?? string.Empty, StringComparer.OrdinalIgnoreCase)
        };

        return sorted.ToList();
    }

    private static (bool IsSuspect, string? Reason) DetectHistorySuspect(decimal lastPrice, decimal? avgPrice)
    {
        if (avgPrice is null or <= 0)
        {
            return (false, null);
        }

        var deviation = Math.Abs(lastPrice - avgPrice.Value) / avgPrice.Value;
        if (deviation > LastAvgDeviationRatio)
        {
            var pct = (int)(LastAvgDeviationRatio * 100);
            return (true, $"最新价 ¥{lastPrice:F2} 偏离均价 ¥{avgPrice:F2} 超过 {pct}%");
        }

        return (false, null);
    }

    private static (bool IsSuspect, string? Reason) DetectSourceSuspect(decimal? price, decimal? qty)
    {
        if (price is > 0 && qty is > 0 && Math.Abs(price.Value - qty.Value) < 0.01m)
        {
            return (true, "单价与数量相同，疑似数量误填为单价");
        }

        return (false, null);
    }

    private sealed class PriceSourceQueryRow
    {
        public string Fabh { get; set; } = string.Empty;
        public string Xbm { get; set; } = string.Empty;
        public string Xmc { get; set; } = string.Empty;
        public string Xggxh { get; set; } = string.Empty;
        public decimal? XbjDj { get; set; }
        public decimal? Xsl { get; set; }
        public DateTime? XbjbDatetime { get; set; }
        public string Xwzdh { get; set; } = string.Empty;
        public string Famc { get; set; } = string.Empty;
        public int Dqzt { get; set; }
        public string SourceType { get; set; } = string.Empty;
    }
}
