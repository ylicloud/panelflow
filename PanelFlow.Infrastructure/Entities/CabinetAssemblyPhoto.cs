namespace PanelFlow.Infrastructure.Entities;

public class CabinetAssemblyPhoto
{
    public long Id { get; set; }
    public string Fabh { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string? OriginalFileName { get; set; }
    public int FileSize { get; set; }
    public string? ContentType { get; set; }
    public int DisplayOrder { get; set; }
    public DateTime UploadedAt { get; set; }
    public string? UploadedBy { get; set; }
}
