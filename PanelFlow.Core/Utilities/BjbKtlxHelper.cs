namespace PanelFlow.Core.Utilities;

/// <summary>
/// BJB.x_ktlx 柜体类型常量与按单元名称推断（见 Docs/database/bjb-x-ktlx-design.md §5.1）。
/// </summary>
public static class BjbKtlxHelper
{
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
}
