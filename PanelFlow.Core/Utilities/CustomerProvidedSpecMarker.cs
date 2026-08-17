namespace PanelFlow.Core.Utilities;

/// <summary>
/// 客户提供元件在规格型号 <c>x_ggxh</c> 上的前缀标记（采购可忽略）。
/// 前缀 <c>[客]</c>：ASCII 括号各 1 字节 + 汉字「客」2 字节（GBK）= 4 字节。
/// 加前缀后若超过字段上限，应<strong>保留前缀、截断型号末尾</strong>（客户件型号不全也不影响采购）。
/// </summary>
public static class CustomerProvidedSpecMarker
{
    public const string Prefix = "[客]";

    public static bool HasPrefix(string? spec)
    {
        var s = (spec ?? string.Empty).Trim();
        return s.StartsWith(Prefix, StringComparison.Ordinal);
    }

    /// <summary>已有前缀则去掉，否则加到最前面（不做长度截断；截断由调用方按 char 字节上限处理）。</summary>
    public static string Toggle(string? spec)
    {
        var s = (spec ?? string.Empty).Trim();
        if (s.StartsWith(Prefix, StringComparison.Ordinal))
            return s[Prefix.Length..].TrimStart();
        return Prefix + s;
    }
}
