using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PanelFlow.Core.Interfaces;
using PanelFlow.Infrastructure.Data;
using PanelFlow.Infrastructure.Entities;
using QRCoder;

namespace PanelFlow.Infrastructure.Services;

public class CabinetQrService : ICabinetQrService
{
    private const string TokenChars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
    private const int TokenLength = 8;
    private const string DefaultPublicBaseUrl = "https://dk.ruby.ren";

    private static readonly string[] NonCabinetNameKeywords =
    {
        "侧板", "备件", "运费", "保费", "计算机", "安装费",
        "L1系统", "l1系统", "L2系统", "l2系统"
    };

    private readonly ApplicationDbContext _db;
    private readonly string _publicBaseUrl;

    public CabinetQrService(ApplicationDbContext db, IConfiguration configuration)
    {
        _db = db;
        var configured = (configuration["CabinetQr:PublicBaseUrl"] ?? string.Empty).Trim().TrimEnd('/');
        _publicBaseUrl = string.IsNullOrWhiteSpace(configured) ? DefaultPublicBaseUrl : configured;
    }

    public async Task<CabinetQrLinkDto> GetOrCreateLinkAsync(
        string fabh,
        string unitCode,
        string? createdBy,
        CancellationToken cancellationToken = default)
    {
        var quotationNo = NormalizeFabh(fabh);
        var cabinetCode = NormalizeUnitCode(unitCode);
        await EnsureCabinetExistsAsync(quotationNo, cabinetCode, cancellationToken);

        var existing = await _db.CabinetQrLinks
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.Fabh == quotationNo && x.UnitCode == cabinetCode && x.IsActive,
                cancellationToken);

        if (existing != null)
            return ToDto(existing);

        var entity = new CabinetQrLink
        {
            Token = await GenerateUniqueTokenAsync(cancellationToken),
            Fabh = quotationNo,
            UnitCode = cabinetCode,
            IsActive = true,
            CreatedAt = DateTime.Now,
            CreatedBy = string.IsNullOrWhiteSpace(createdBy) ? null : createdBy.Trim()
        };

        _db.CabinetQrLinks.Add(entity);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    public async Task<CabinetQrLinkDto?> ResolveTokenAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeToken(token);
        if (normalized == null)
            return null;

        var row = await _db.CabinetQrLinks
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Token == normalized && x.IsActive, cancellationToken);

        return row == null ? null : ToDto(row);
    }

    public async Task<List<CabinetQrLabelDto>> GetOrCreateProjectLabelsAsync(
        string fabh,
        string? createdBy,
        CancellationToken cancellationToken = default)
    {
        var quotationNo = NormalizeFabh(fabh);

        var quotation = await _db.BjfatQuotations
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new { x.fabh, x.famc })
            .FirstOrDefaultAsync(cancellationToken);
        if (quotation == null)
            throw new InvalidOperationException("报价单不存在");

        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim()
            })
            .ToListAsync(cancellationToken);

        var cabinets = rows
            .Where(x => x.Code.Length == 4 && x.Code != "0" && x.Code != "9999")
            .GroupBy(x => x.Code, StringComparer.Ordinal)
            .Select(g => new { Code = g.Key, Name = g.First().Name })
            .Where(x => !IsExcludedByName(x.Name))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();

        var quotationName = (quotation.famc ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationName))
            quotationName = quotationNo;

        var labels = new List<CabinetQrLabelDto>(cabinets.Count);
        foreach (var cabinet in cabinets)
        {
            var link = await GetOrCreateLinkAsync(quotationNo, cabinet.Code, createdBy, cancellationToken);
            labels.Add(new CabinetQrLabelDto
            {
                Fabh = quotationNo,
                QuotationName = quotationName,
                UnitCode = cabinet.Code,
                CabinetName = string.IsNullOrWhiteSpace(cabinet.Name) ? cabinet.Code : cabinet.Name,
                Token = link.Token,
                PublicUrl = link.PublicUrl,
                QrPng = GenerateQrPng(link.PublicUrl)
            });
        }

        return labels;
    }

    public byte[] GenerateQrPng(string url, int pixelsPerModule = 8)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);
        var qrCode = new PngByteQRCode(data);
        return qrCode.GetGraphic(pixelsPerModule);
    }

    private CabinetQrLinkDto ToDto(CabinetQrLink row) => new()
    {
        Token = row.Token,
        Fabh = row.Fabh.Trim(),
        UnitCode = row.UnitCode.Trim(),
        PublicUrl = BuildPublicUrl(row.Token)
    };

    private string BuildPublicUrl(string token)
    {
        if (string.IsNullOrWhiteSpace(_publicBaseUrl))
            return $"/c/{token}";

        return $"{_publicBaseUrl}/c/{token}";
    }

    private async Task EnsureCabinetExistsAsync(
        string fabh,
        string unitCode,
        CancellationToken cancellationToken)
    {
        var quotationExists = await _db.BjfatQuotations
            .AsNoTracking()
            .AnyAsync(x => x.fabh == fabh, cancellationToken);
        if (!quotationExists)
            throw new InvalidOperationException("报价单不存在");

        var cabinetExists = await _db.BjbItems
            .AsNoTracking()
            .AnyAsync(
                x => x.fabh == fabh && (x.x_bm ?? string.Empty).Trim() == unitCode,
                cancellationToken);
        if (!cabinetExists)
            throw new InvalidOperationException("控制柜不存在");
    }

    private async Task<string> GenerateUniqueTokenAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var token = CreateRandomToken();
            var exists = await _db.CabinetQrLinks
                .AsNoTracking()
                .AnyAsync(x => x.Token == token, cancellationToken);
            if (!exists)
                return token;
        }

        throw new InvalidOperationException("无法生成唯一短链标识，请稍后重试");
    }

    private static string CreateRandomToken()
    {
        Span<char> buffer = stackalloc char[TokenLength];
        Span<byte> randomBytes = stackalloc byte[TokenLength];
        RandomNumberGenerator.Fill(randomBytes);
        for (var i = 0; i < TokenLength; i++)
            buffer[i] = TokenChars[randomBytes[i] % TokenChars.Length];
        return new string(buffer);
    }

    private static string NormalizeFabh(string fabh)
    {
        var value = (fabh ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("报价单编号不能为空", nameof(fabh));
        return value;
    }

    private static string NormalizeUnitCode(string unitCode)
    {
        var value = (unitCode ?? string.Empty).Trim();
        if (value.Length != 4)
            throw new ArgumentException("控制柜编码必须为 4 位", nameof(unitCode));
        return value;
    }

    private static string? NormalizeToken(string token)
    {
        var value = (token ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static bool IsExcludedByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        foreach (var kw in NonCabinetNameKeywords)
        {
            if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
