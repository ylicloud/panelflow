using System.Text;

namespace PanelFlow.Core.Utilities;

/// <summary>
/// BJB.x_ktlx 柜体类型常量与按单元名称推断（见 Docs/database/bjb-x-ktlx-design.md §5.1）。
/// </summary>
public static class BjbKtlxHelper
{
    /// <summary>柜/台/箱/盒数量汇总（不含「其他」）。</summary>
    public readonly record struct KtlxCountSummary(int Cabinet, int Console, int Box, int Case)
    {
        public int Total => Cabinet + Console + Box + Case;

        public KtlxCountSummary Add(int? ktlx) => ktlx switch
        {
            BjbKtlxHelper.Cabinet => this with { Cabinet = Cabinet + 1 },
            BjbKtlxHelper.Console => this with { Console = Console + 1 },
            BjbKtlxHelper.Box => this with { Box = Box + 1 },
            BjbKtlxHelper.Case => this with { Case = Case + 1 },
            _ => this
        };
    }

    public const int Cabinet = 1;   // 控制柜
    public const int Console = 2;   // 操作台
    public const int Box = 3;       // 操作箱
    public const int Case = 4;      // 操作盒
    public const int Other = 5;     // 其他

    public static string GetDisplayName(int ktlx) => ktlx switch
    {
        Cabinet => "控制柜",
        Console => "操作台",
        Box => "操作箱",
        Case => "操作盒",
        Other => "其他",
        _ => "未知"
    };

    public static string GetDisplayName(int? ktlx) =>
        ktlx.HasValue ? GetDisplayName(ktlx.Value) : string.Empty;

    /// <summary>简称：柜/台/箱/盒；非 1–4 返回空串。</summary>
    public static string GetShortName(int ktlx) => ktlx switch
    {
        Cabinet => "柜",
        Console => "台",
        Box => "箱",
        Case => "盒",
        _ => string.Empty
    };

    public static string GetShortName(int? ktlx) =>
        ktlx.HasValue ? GetShortName(ktlx.Value) : string.Empty;

    public static bool IsValid(int? ktlx) =>
        !ktlx.HasValue || (ktlx.Value >= Cabinet && ktlx.Value <= Other);

    /// <summary>属性页壳体类型：仅允许 null 或 1–4。</summary>
    public static bool IsValidHousingType(int? ktlx) =>
        !ktlx.HasValue || (ktlx.Value >= Cabinet && ktlx.Value <= Case);

    public static bool IsShortName(string? name)
    {
        var t = (name ?? string.Empty).Trim();
        return t is "柜" or "台" or "箱" or "盒";
    }

    /// <summary>
    /// 「同步壳体尺寸」写入的器件 L3 名称：<c>[柜]+P1控制柜</c>（简称加括号 + Level1.x_mc 原文，不裁剪）。
    /// </summary>
    public static string FormatSyncedHousingBodyName(int ktlx, string? level1UnitName)
    {
        var shortName = GetShortName(ktlx);
        if (string.IsNullOrEmpty(shortName))
            return string.Empty;

        return $"[{shortName}]{level1UnitName ?? string.Empty}";
    }

    /// <summary>
    /// 是否为同步壳体尺寸产生的器件 L3：历史纯简称「柜/台/箱/盒」，或新格式以「[柜]/[台]/[箱]/[盒]」开头。
    /// </summary>
    public static bool IsSyncedHousingBodyName(string? name)
    {
        var t = (name ?? string.Empty).Trim();
        if (IsShortName(t))
            return true;

        return t.StartsWith("[柜]", StringComparison.Ordinal)
               || t.StartsWith("[台]", StringComparison.Ordinal)
               || t.StartsWith("[箱]", StringComparison.Ordinal)
               || t.StartsWith("[盒]", StringComparison.Ordinal);
    }

    /// <summary>将展示名或简称解析为枚举值；空串 → null；无法识别 → false。</summary>
    public static bool TryParseDisplayName(string? label, out int? ktlx)
    {
        var t = (label ?? string.Empty).Trim();
        if (t.Length == 0)
        {
            ktlx = null;
            return true;
        }

        ktlx = t switch
        {
            "控制柜" or "柜" => Cabinet,
            "操作台" or "台" => Console,
            "操作箱" or "箱" => Box,
            "操作盒" or "盒" => Case,
            "其他" => Other,
            _ => null
        };
        return ktlx.HasValue;
    }

    /// <summary>仅解析简称柜/台/箱/盒；空串 → null。</summary>
    public static bool TryParseShortName(string? label, out int? ktlx)
    {
        var t = (label ?? string.Empty).Trim();
        if (t.Length == 0)
        {
            ktlx = null;
            return true;
        }

        ktlx = t switch
        {
            "柜" => Cabinet,
            "台" => Console,
            "箱" => Box,
            "盒" => Case,
            _ => null
        };
        return ktlx.HasValue;
    }

    /// <summary>
    /// 按 Level 1 单元名称推断壳体类型。仅用于实体单元导入；费用项应写 NULL，勿调用本方法。
    /// </summary>
    public static int InferFromUnitName(string? name)
    {
        var n = (name ?? string.Empty).Trim();
        if (n.Length == 0)
        {
            return Other;
        }

        var last = n[^1];

        // 顺序：柜 → 台 → 箱 → 盒 → 其他（命中即停）
        if (last == '柜' || n.Contains("+P", StringComparison.Ordinal))
        {
            return Cabinet;
        }

        if (last == '台' || n.Contains("+T", StringComparison.Ordinal))
        {
            return Console;
        }

        if (last == '箱'
            || n.Contains("+XB", StringComparison.Ordinal)
            || n.Contains("+B", StringComparison.Ordinal)
            || n.Contains("+JB", StringComparison.Ordinal))
        {
            return Box;
        }

        if (last == '盒')
        {
            return Case;
        }

        return Other;
    }

    /// <summary>
    /// 从若干 x_ktlx 值累计柜/台/箱/盒数量（忽略 null、其他、非法值）。
    /// </summary>
    public static KtlxCountSummary CountFromValues(IEnumerable<int?> ktlxValues)
    {
        var summary = new KtlxCountSummary();
        if (ktlxValues == null)
        {
            return summary;
        }

        foreach (var ktlx in ktlxValues)
        {
            summary = summary.Add(ktlx);
        }

        return summary;
    }

    /// <summary>
    /// 按业务键（如 fabh）分组累计柜/台/箱/盒数量。
    /// </summary>
    public static Dictionary<string, KtlxCountSummary> AggregateByKey(
        IEnumerable<(string Key, int? Ktlx)> rows,
        StringComparer? keyComparer = null)
    {
        var comparer = keyComparer ?? StringComparer.OrdinalIgnoreCase;
        var map = new Dictionary<string, KtlxCountSummary>(comparer);
        if (rows == null)
        {
            return map;
        }

        foreach (var (key, ktlx) in rows)
        {
            var k = (key ?? string.Empty).Trim();
            if (k.Length == 0)
            {
                continue;
            }

            map.TryGetValue(k, out var summary);
            map[k] = summary.Add(ktlx);
        }

        return map;
    }

    /// <summary>
    /// 格式化为「5柜3台2箱」；数量为 0 的类型省略；全 0 返回空串。
    /// </summary>
    public static string FormatSummary(KtlxCountSummary summary)
    {
        if (summary.Total == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(16);
        if (summary.Cabinet > 0) sb.Append(summary.Cabinet).Append('柜');
        if (summary.Console > 0) sb.Append(summary.Console).Append('台');
        if (summary.Box > 0) sb.Append(summary.Box).Append('箱');
        if (summary.Case > 0) sb.Append(summary.Case).Append('盒');
        return sb.ToString();
    }

    /// <summary>见 <see cref="FormatSummary(KtlxCountSummary)"/>。</summary>
    public static string FormatSummary(IEnumerable<int?> ktlxValues) =>
        FormatSummary(CountFromValues(ktlxValues));
}
