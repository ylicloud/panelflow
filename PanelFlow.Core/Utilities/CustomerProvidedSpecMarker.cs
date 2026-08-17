namespace PanelFlow.Core.Utilities;

/// <summary>
/// 客户提供元件在规格型号 <c>x_ggxh</c> 上的前缀标记（采购可忽略）。
/// 正式前缀 <c>(客)</c>：圆括号各 1 字节 +「客」2 字节（GBK）= 4 字节。
/// 圆括号及括号内文字会被 <see cref="SpecNormalizer"/> 跳过，故<strong>不影响</strong>指纹 / 参考价。
/// 仍识别旧前缀 <c>[客]</c>（切换时去掉或升级为圆括号形式）。
/// 加前缀后若超过字段上限，应<strong>保留前缀、截断型号末尾</strong>。
/// </summary>
public static class CustomerProvidedSpecMarker
{
    /// <summary>正式前缀（圆括号，不进指纹）。</summary>
    public const string Prefix = "(客)";

    /// <summary>历史方括号前缀（已废弃；仍可识别并去掉）。</summary>
    public const string LegacyPrefix = "[客]";

    public static bool HasPrefix(string? spec)
    {
        var s = (spec ?? string.Empty).Trim();
        return s.StartsWith(Prefix, StringComparison.Ordinal)
               || s.StartsWith(LegacyPrefix, StringComparison.Ordinal);
    }

    /// <summary>
    /// 已有正式或旧前缀则去掉；否则加上正式前缀 <c>(客)</c>。
    /// 不做长度截断；截断由调用方按 char 字节上限处理。
    /// </summary>
    public static string Toggle(string? spec)
    {
        var s = (spec ?? string.Empty).Trim();
        if (s.StartsWith(Prefix, StringComparison.Ordinal))
            return s[Prefix.Length..].TrimStart();
        if (s.StartsWith(LegacyPrefix, StringComparison.Ordinal))
            return s[LegacyPrefix.Length..].TrimStart();
        return Prefix + s;
    }
}
