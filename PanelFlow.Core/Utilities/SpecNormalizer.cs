using System.Text;

namespace PanelFlow.Core.Utilities;

/// <summary>
/// 型号规格标准化指纹（x_wzdh），须与 SQL <c>dbo.F_CleanString</c> 输出一致。
/// 白名单策略：仅保留字母、数字、小数点、中文、常用单位符号。
/// 示例：D-ST 2.5 → dst2.5；14KΩ → 14kω。
/// </summary>
public static class SpecNormalizer
{
    /// <summary>
    /// 额外允许的字符（已小写后匹配）。含小数点与电气常用单位符。
    /// Ω 经 ToLowerInvariant 会变成 ω，故列表含 ω；同时保留 Ω 以防未降写路径。
    /// </summary>
    private const string AllowedExtra = ".μωΩ°±℃φ";

    public static string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var source = input.ToLowerInvariant()
            .Replace("\r", "", StringComparison.Ordinal)
            .Replace("\n", "", StringComparison.Ordinal)
            .Replace("\t", "", StringComparison.Ordinal)
            .Replace("\u00A0", "", StringComparison.Ordinal)
            .Replace("\u200B", "", StringComparison.Ordinal);

        var sb = new StringBuilder(source.Length);
        var parenDepth = 0;

        for (var i = 0; i < source.Length; i++)
        {
            var ch = source[i];
            var rawCode = (int)ch;

            if (rawCode == 12288)
                ch = ' ';
            else if (rawCode is >= 65281 and <= 65374)
                ch = (char)(rawCode - 65248);

            ch = char.ToLowerInvariant(ch);

            if (ch == '(')
            {
                var hasClose = source.IndexOf(')', i + 1) >= 0
                               || source.IndexOf('\uFF09', i + 1) >= 0;
                if (hasClose)
                    parenDepth++;
                continue;
            }

            if (ch == ')')
            {
                if (parenDepth > 0)
                    parenDepth--;
                continue;
            }

            if (parenDepth > 0)
                continue;

            if (IsAllowed(ch))
                sb.Append(ch);
        }

        return sb.ToString();
    }

    private static bool IsAllowed(char ch)
    {
        if (ch is >= 'a' and <= 'z') return true;
        if (ch is >= '0' and <= '9') return true;
        var code = (int)ch;
        if (code is >= 0x4E00 and <= 0x9FFF) return true; // 中文
        return AllowedExtra.IndexOf(ch) >= 0;
    }
}
