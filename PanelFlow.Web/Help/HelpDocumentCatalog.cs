namespace PanelFlow.Web.Help;

/// <summary>
/// 报价员手册文档白名单与「当前路由 → 本页说明」映射。
/// </summary>
public static class HelpDocumentCatalog
{
    public const string DefaultDocId = "README";
    public const string ImportantNoticesDocId = "重要须知-报价员";
    public const string FaqDocId = "faq";

    /// <summary>允许在线阅读的手册文件（不含扩展名）。</summary>
    public static IReadOnlyDictionary<string, string> Documents { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["README"] = "README.md",
        ["01-login"] = "01-login.md",
        ["02-customers"] = "02-customers.md",
        ["03-quotation-list"] = "03-quotation-list.md",
        ["04-excel-merge-import"] = "04-excel-merge-import.md",
        ["05-structure-maintain"] = "05-structure-maintain.md",
        ["06-fill-price"] = "06-fill-price.md",
        ["07-formal-summary"] = "07-formal-summary.md",
        ["08-contract"] = "08-contract.md",
        ["09-master-data"] = "09-master-data.md",
        ["10-quick-quote"] = "10-quick-quote.md",
        ["faq"] = "faq.md",
        ["重要须知-报价员"] = "重要须知-报价员.md",
    };

    /// <summary>按控制器/动作解析本页说明文档 Id；未命中返回 README。</summary>
    public static string ResolveDocIdForRoute(string? controller, string? action, string? viewDataOverride)
    {
        if (!string.IsNullOrWhiteSpace(viewDataOverride))
        {
            var key = NormalizeDocId(viewDataOverride);
            if (Documents.ContainsKey(key))
                return key;
        }

        var c = (controller ?? string.Empty).Trim();
        var a = (action ?? string.Empty).Trim();

        if (c.Equals("Help", StringComparison.OrdinalIgnoreCase))
            return DefaultDocId;

        if (c.Equals("Account", StringComparison.OrdinalIgnoreCase))
            return "01-login";

        if (c.Equals("Customer", StringComparison.OrdinalIgnoreCase))
            return "02-customers";

        if (c.Equals("Contract", StringComparison.OrdinalIgnoreCase))
            return "08-contract";

        if (c.Equals("ElementDict", StringComparison.OrdinalIgnoreCase)
            || c.Equals("PackagingFee", StringComparison.OrdinalIgnoreCase)
            || c.Equals("PriceHistory", StringComparison.OrdinalIgnoreCase)
            || c.Equals("SysAdmin", StringComparison.OrdinalIgnoreCase))
            return "09-master-data";

        if (c.Equals("QuickQuote", StringComparison.OrdinalIgnoreCase)
            && a.Equals("Index", StringComparison.OrdinalIgnoreCase))
            return "10-quick-quote";

        if (c.Equals("Quotation", StringComparison.OrdinalIgnoreCase))
        {
            return a.ToLowerInvariant() switch
            {
                "index" or "create" or "edit" or "details" or "clone" => "03-quotation-list",
                "mergeexcel" or "importcomponents" or "uploadimportexcel" => "04-excel-merge-import",
                "structuremaintain" => "05-structure-maintain",
                "fillprice" or "price" => "06-fill-price",
                "summary" => "07-formal-summary",
                _ => "03-quotation-list",
            };
        }

        return DefaultDocId;
    }

    public static string NormalizeDocId(string? docId)
    {
        var raw = (docId ?? string.Empty).Trim();
        if (raw.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            raw = raw[..^3];
        if (string.IsNullOrEmpty(raw) || raw.Equals("index", StringComparison.OrdinalIgnoreCase))
            return DefaultDocId;
        return raw;
    }

    public static bool TryGetFileName(string? docId, out string fileName)
    {
        var key = NormalizeDocId(docId);
        if (Documents.TryGetValue(key, out var name))
        {
            fileName = name;
            return true;
        }

        fileName = string.Empty;
        return false;
    }

    public static IReadOnlyList<(string Id, string Title)> TocEntries { get; } =
    [
        (DefaultDocId, "操作手册首页"),
        ("01-login", "登录与账号"),
        ("02-customers", "客户"),
        ("03-quotation-list", "报价单列表"),
        ("04-excel-merge-import", "Excel 合并导入"),
        ("05-structure-maintain", "结构维护"),
        ("06-fill-price", "填价（三视图）"),
        ("07-formal-summary", "正式汇总"),
        ("08-contract", "制造合同"),
        ("09-master-data", "基础数据"),
        ("10-quick-quote", "快速报价：核对工作台"),
        (FaqDocId, "常见问题"),
        (ImportantNoticesDocId, "重要须知"),
    ];
}
