namespace PanelFlow.Core.Models;

public class CabinetPhotoDto
{
    public long Id { get; set; }
    public string Url { get; set; } = string.Empty;
    public string? OriginalFileName { get; set; }
    public int FileSize { get; set; }
    public int DisplayOrder { get; set; }
    public DateTime UploadedAt { get; set; }
    public string? UploadedBy { get; set; }
}

public class CabinetPhotoUploadRequest
{
    public string Fabh { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public byte[] Content { get; set; } = Array.Empty<byte>();
}
