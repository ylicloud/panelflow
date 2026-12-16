using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using PanelFlow.Core.Models.QuickQuote;

namespace PanelFlow.Web.Models;

public sealed record QuickQuotePage(int MaxFiles, long MaxBatchBytes, int MaxFileBytes);

// Core 记录的属性注解由草稿服务验证。MVC 只验证外层请求，避免把属性注解当成记录构造参数注解。
public sealed class QuickQuoteCreate
{
    public Guid RequestId { get; init; }
    [ValidateNever] public required DraftSelection[] Files { get; init; }
}

public class QuickQuoteChange
{
    [Range(1, long.MaxValue)] public long DraftId { get; init; }
    [Required, MaxLength(32)] public string RowVersion { get; init; } = "";
    public DraftRevision Revision() => new(DraftId, RowVersion);
}

public sealed class QuickQuoteFileChange : QuickQuoteChange
{
    [Range(1, long.MaxValue)] public long FileId { get; init; }
    public long ByteLength { get; init; }
    public bool ReuseOriginal { get; init; }
    [MaxLength(500)] public string? Reason { get; init; }
}

public sealed class QuickQuoteMove : QuickQuoteChange
{
    [Required, MinLength(1)] public long[] SourceRowIds { get; init; } = [];
    [Required, MaxLength(256)] public string GroupName { get; init; } = "";
    public QuickQuoteChange? Target { get; init; }
}

public sealed class QuickQuoteNewUnit : QuickQuoteChange
{
    [Range(1, long.MaxValue)] public long GroupId { get; init; }
    [Required, MaxLength(256)] public string Name { get; init; } = "";
}

public sealed class QuickQuoteReview<T> : QuickQuoteChange
{
    [ValidateNever] public required T[] Edits { get; init; }
}

public sealed class QuickQuoteReopen : QuickQuoteChange
{
    [Range(3, 4)] public byte Step { get; init; }
    [Required, MaxLength(500)] public string Reason { get; init; } = "";
}
