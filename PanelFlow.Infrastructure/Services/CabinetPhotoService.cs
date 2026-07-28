using Microsoft.EntityFrameworkCore;
using PanelFlow.Core.Interfaces;
using PanelFlow.Core.Models;
using PanelFlow.Infrastructure.Data;
using PanelFlow.Infrastructure.Entities;

namespace PanelFlow.Infrastructure.Services;

public class CabinetPhotoService : ICabinetPhotoService
{
    private const int MaxPerCabinet = 5;
    private const int MaxBytes = 5 * 1024 * 1024;

    private static readonly HashSet<string> AllowedContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg",
        "image/jpg",
        "image/png"
    };

    private readonly ApplicationDbContext _db;
    private readonly string _webRootPath;

    public CabinetPhotoService(ApplicationDbContext db, string webRootPath)
    {
        _db = db;
        _webRootPath = string.IsNullOrWhiteSpace(webRootPath)
            ? throw new ArgumentException("webRootPath 不能为空", nameof(webRootPath))
            : webRootPath;
    }

    public async Task<List<CabinetPhotoDto>> ListAsync(
        string fabh, string unitCode, CancellationToken cancellationToken = default)
    {
        var (f, u) = Normalize(fabh, unitCode);
        return await _db.CabinetAssemblyPhotos.AsNoTracking()
            .Where(x => x.Fabh == f && x.UnitCode == u)
            .OrderBy(x => x.DisplayOrder).ThenBy(x => x.Id)
            .Select(x => new CabinetPhotoDto
            {
                Id = x.Id,
                Url = "/" + x.FilePath.Replace('\\', '/'),
                OriginalFileName = x.OriginalFileName,
                FileSize = x.FileSize,
                DisplayOrder = x.DisplayOrder,
                UploadedAt = x.UploadedAt,
                UploadedBy = x.UploadedBy
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<CabinetPhotoDto> UploadAsync(
        CabinetPhotoUploadRequest request, string uploadedBy,
        CancellationToken cancellationToken = default)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        var (f, u) = Normalize(request.Fabh, request.UnitCode);

        if (request.Content == null || request.Content.Length == 0)
            throw new InvalidOperationException("上传内容为空");
        if (request.Content.Length > MaxBytes)
            throw new InvalidOperationException("单张照片不能超过 5MB");
        if (!AllowedContentTypes.Contains(request.ContentType ?? string.Empty))
            throw new InvalidOperationException("仅支持 JPEG / PNG 图片");

        var count = await _db.CabinetAssemblyPhotos
            .CountAsync(x => x.Fabh == f && x.UnitCode == u, cancellationToken);
        if (count >= MaxPerCabinet)
            throw new InvalidOperationException("每柜最多 5 张，请先删除后再上传");

        var now = DateTime.Now;
        var ext = ExtensionFor(request.ContentType);
        var relDir = Path.Combine("uploads", "assembly", now.ToString("yyyy"), now.ToString("MM"));
        var relPath = Path.Combine(relDir, $"{Guid.NewGuid():N}{ext}").Replace('\\', '/');

        var absDir = Path.Combine(_webRootPath, relDir);
        Directory.CreateDirectory(absDir);
        var absPath = Path.Combine(_webRootPath, relPath.Replace('/', Path.DirectorySeparatorChar));
        await File.WriteAllBytesAsync(absPath, request.Content, cancellationToken);

        var maxOrder = await _db.CabinetAssemblyPhotos
            .Where(x => x.Fabh == f && x.UnitCode == u)
            .Select(x => (int?)x.DisplayOrder)
            .MaxAsync(cancellationToken) ?? -1;

        var row = new CabinetAssemblyPhoto
        {
            Fabh = f,
            UnitCode = u,
            FilePath = relPath,
            OriginalFileName = string.IsNullOrWhiteSpace(request.OriginalFileName) ? null : request.OriginalFileName.Trim(),
            FileSize = request.Content.Length,
            ContentType = request.ContentType,
            DisplayOrder = maxOrder + 1,
            UploadedAt = now,
            UploadedBy = string.IsNullOrWhiteSpace(uploadedBy) ? null : uploadedBy.Trim()
        };
        _db.CabinetAssemblyPhotos.Add(row);
        await _db.SaveChangesAsync(cancellationToken);

        return new CabinetPhotoDto
        {
            Id = row.Id,
            Url = "/" + row.FilePath,
            OriginalFileName = row.OriginalFileName,
            FileSize = row.FileSize,
            DisplayOrder = row.DisplayOrder,
            UploadedAt = row.UploadedAt,
            UploadedBy = row.UploadedBy
        };
    }

    public async Task DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.CabinetAssemblyPhotos
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (row == null) return;

        var absPath = Path.Combine(_webRootPath, row.FilePath.Replace('/', Path.DirectorySeparatorChar));
        try
        {
            if (File.Exists(absPath)) File.Delete(absPath);
        }
        catch
        {
            // 文件删失败不影响 DB 元数据清理，遗留孤儿由运维层清理
        }

        _db.CabinetAssemblyPhotos.Remove(row);
        await _db.SaveChangesAsync(cancellationToken);
    }

    private static string ExtensionFor(string? contentType) => contentType?.ToLowerInvariant() switch
    {
        "image/png" => ".png",
        "image/jpg" => ".jpg",
        _ => ".jpg"
    };

    private static (string, string) Normalize(string fabh, string unitCode)
    {
        var f = (fabh ?? string.Empty).Trim();
        var u = (unitCode ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(f)) throw new ArgumentException("报价单编号不能为空", nameof(fabh));
        if (string.IsNullOrEmpty(u)) throw new ArgumentException("柜编码不能为空", nameof(unitCode));
        return (f, u);
    }
}
