using System.Collections.Immutable;
using PanelFlow.Core.Models.QuickQuote;
using static PanelFlow.Core.Models.QuickQuote.BomField;

namespace PanelFlow.Core.Services.QuickQuote;

internal static class BomColumnDetector
{
    private static BomField? Field(string text) =>
        string.Concat(text.Where(c => !char.IsWhiteSpace(c))).TrimEnd(':', '：').ToUpperInvariant() switch
        {
            "序号" or "项次" or "NO" or "NO." => Serial,
            "柜号" or "柜名" or "控制柜号" or "柜编号" or "控制柜编号" or "单元号" or "单元名称" or "柜体编号" => Cabinet,
            "元件代号" or "元件位号" or "设备位号" or "代号" or "位号" or "TAG" => Tag,
            "放置" or "位置" or "安装位置" => Placement,
            "名称" or "元件名称" or "品名" or "物料名称" or "设备名称" or "产品名称" or "NAME" => Name,
            "型号" or "规格" or "型号规格" or "规格型号" or "型号/规格" or "规格/型号" or "订货号" or "MODEL" => Spec,
            "数量" or "用量" or "总数量" or "数量合计" or "单台数量" or "QTY" or "QTY." or "QUANTITY" => Quantity,
            "单位" or "计量单位" or "UNIT" => Unit,
            "厂商" or "厂家" or "制造厂" or "制造商" or "生产厂家" or "生产厂商" or "品牌" => Manufacturer,
            "备注" or "说明" or "备注说明" or "REMARK" => Remark,
            _ => null
        };

    internal sealed record Header(int Index, int Height, Dictionary<int, BomField> Fields);

    public static List<Header> FindHeaders(ImmutableArray<BomSourceRow> rows)
    {
        var headers = new List<Header>();
        // 前置说明、长空白、重复表头及换列均不能终止后续识别。
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var fields = ReadFields(row);
            if (IsHeader(fields))
                headers.Add(new(i, 1, fields));
            else if (i + 1 < rows.Length && rows[i + 1].RowNo == row.RowNo + 1 &&
                     row.Cells.All(c => c.Kind == BomValueKind.Text) &&
                     rows[i + 1].Cells.All(c => c.Kind == BomValueKind.Text))
            {
                var lower = ReadFields(rows[i + 1]);
                if (IsHeader(lower)) continue;
                var combined = new Dictionary<int, BomField>(fields);
                foreach (var cell in rows[i + 1].Cells)
                {
                    var top = Value(row, cell.ColumnNo);
                    if (Field(top + cell.DisplayText) is { } joined)
                        combined[cell.ColumnNo] = joined;
                    else if (top == null && lower.TryGetValue(cell.ColumnNo, out var field))
                        combined[cell.ColumnNo] = field;
                }
                if (!IsHeader(combined)) continue;
                headers.Add(new(i, 2, combined));
                i++;
            }
        }
        return headers;
    }

    private static Dictionary<int, BomField> ReadFields(BomSourceRow row)
    {
        var fields = new Dictionary<int, BomField>();
        foreach (var cell in row.Cells)
            if (Field(cell.DisplayText) is { } field)
                fields[cell.ColumnNo] = field;
        return fields;
    }

    private static bool IsHeader(Dictionary<int, BomField> fields) =>
        (fields.ContainsValue(Name) || fields.ContainsValue(Spec)) &&
        (fields.ContainsValue(Quantity) || fields.Values.Distinct().Count() >= 3);

    public static BomMapping FromHeader(Header header, int start, int end, IEnumerable<BomSourceRow> data,
        string? sheetCode, string? fileCode, List<BomFinding> findings)
    {
        var columns = new Dictionary<BomField, int>();
        var confidence = BomConfidence.High;
        var evidence = $"第 {start} 行起 {header.Height} 行表头，按列名匹配";
        foreach (var group in header.Fields.GroupBy(p => p.Value))
        {
            if (group.Count() == 1) columns.Add(group.Key, group.First().Key);
            else
            {
                confidence = BomConfidence.Low;
                findings.Add(new(BomIssue.AmbiguousField,
                    $"第 {string.Join("、", group.Select(p => p.Key))} 列均可能为 {group.Key}，未自动选择", start));
            }
        }
        if (!columns.ContainsKey(Quantity) || !(columns.ContainsKey(Name) || columns.ContainsKey(Spec)))
        {
            confidence = BomConfidence.Low;
            findings.Add(new(BomIssue.MissingMapping, "缺少可用的数量或名称/型号映射", start));
        }

        // 有独立的放置列，且代号列稳定匹配来源时，才建议纠正错标的柜号列。
        if (!header.Fields.ContainsValue(Cabinet) && columns.TryGetValue(Tag, out var tag) &&
            columns.TryGetValue(Placement, out var placement))
        {
            var values = data.Select(r => Value(r, tag)).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            if (values is [var code] && (SameCode(code, fileCode) || SameCode(code, sheetCode)))
            {
                columns[Cabinet] = tag;
                columns[Tag] = placement;
                columns.Remove(Placement);
                confidence = BomConfidence.Medium;
                evidence = $"第 {tag} 列固定为 {code}，与来源编号一致；建议第 {placement} 列作位号";
                findings.Add(new(BomIssue.InferredCabinet, evidence, start, tag));
            }
        }
        return new(start, end, start, columns.ToImmutableDictionary(), confidence, evidence);
    }

    public static BomMapping? WithoutHeader(BomSourceRow[] rows, List<BomFinding> findings)
    {
        if (rows.Length == 0) return null;
        var sample = rows.Take(15).ToArray();
        bool Fits(int qty, int last) => sample.Count(row =>
            int.TryParse(Value(row, 1), out _) && row.Cells.All(c => c.ColumnNo <= last) &&
            Value(row, qty) is { Length: > 0 } q && char.IsDigit(q[0]) &&
            (Value(row, 2) != null || Value(row, 3) != null)) * 2 > sample.Length;
        var wide = Fits(6, 8);
        var compact = Fits(4, 5);
        if (wide == compact) return null;
        BomField[] order = wide
            ? [Serial, Cabinet, Tag, Name, Spec, Quantity, Manufacturer, Remark]
            : [Serial, Tag, Spec, Quantity, Manufacturer];
        var columns = order.Select((field, i) => (field, col: i + 1))
            .ToImmutableDictionary(p => p.field, p => p.col);
        var evidence = $"无表头，按序号及第 {columns[Quantity]} 列数量特征建议{(wide ? "常规" : "五列简化")}布局，保留首行";
        findings.Add(new(BomIssue.NoHeader, evidence, rows[0].RowNo));
        return new(rows[0].RowNo, rows[^1].RowNo, null, columns, BomConfidence.Medium, evidence);
    }

    internal static string? Value(BomSourceRow row, int column) =>
        row.Cells.FirstOrDefault(c => c.ColumnNo == column)?.DisplayText.Trim() is { Length: > 0 } text ? text : null;

    internal static bool SameCode(string a, string? b) =>
        string.Equals(a.TrimEnd('.'), b?.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
}
