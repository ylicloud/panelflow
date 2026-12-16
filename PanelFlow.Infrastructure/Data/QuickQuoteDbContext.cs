using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PanelFlow.Infrastructure.Entities.QuickQuote;

namespace PanelFlow.Infrastructure.Data;

/// <summary>只包含 QQ_ 表，不为共用的历史业务库生成迁移。</summary>
public sealed class QuickQuoteDbContext(DbContextOptions<QuickQuoteDbContext> options) : DbContext(options)
{
    public DbSet<QqBatch> Batches => Set<QqBatch>();
    public DbSet<QqHeader> Drafts => Set<QqHeader>();
    public DbSet<QqFile> Files => Set<QqFile>();
    public DbSet<QqSheet> Sheets => Set<QqSheet>();
    public DbSet<QqSourceRow> Sources => Set<QqSourceRow>();
    public DbSet<QqDecision> Decisions => Set<QqDecision>();
    public DbSet<QqGroup> Groups => Set<QqGroup>();
    public DbSet<QqCabinet> Cabinets => Set<QqCabinet>();
    public DbSet<QqDetail> Details => Set<QqDetail>();
    public DbSet<QqLog> Logs => Set<QqLog>();
    public DbSet<QqTemplate> Templates => Set<QqTemplate>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        EntityTypeBuilder<T> Map<T>(string table, string key, string check) where T : class
        {
            var entity = model.Entity<T>();
            entity.ToTable("QQ_" + table, "dbo", t =>
            {
                t.HasCheckConstraint("CK_QQ_" + table, check);
                foreach (var p in entity.Metadata.GetProperties().Where(p => p.Name.EndsWith("Json")))
                    t.HasCheckConstraint($"CK_QQ_{table}_{p.Name}", $"ISJSON([{p.Name}]) = 1");
            });
            entity.HasKey(key);
            foreach (var p in entity.Metadata.GetProperties())
            {
                if (p.ClrType == typeof(DateTime) || p.ClrType == typeof(DateTime?)) p.SetPrecision(3);
                if (p.ClrType == typeof(decimal) || p.ClrType == typeof(decimal?))
                {
                    p.SetPrecision(18);
                    p.SetScale(4);
                }
                if (p.Name == "RowVer") entity.Property(p.Name).IsRowVersion();
                else if (p.ClrType == typeof(byte[])) p.SetColumnType("binary(32)");
                if (p.ClrType != typeof(string)) continue;
                switch (p.Name)
                {
                    case "State" or "UploadState" or "ParseState" or "ReviewState" or "Disposition" or "Role"
                        or "LayoutHint" or "Visibility" or "Kind" or "DecisionSource" or "QtyMode" or "SupplyScope"
                        or "Action" or "Result": p.SetColumnType("varchar(24)"); break;
                    case "BatchNo" or "DraftNo" or "ParserVersion": p.SetMaxLength(40); break;
                    case "Owner" or "ConfirmedBy" or "DecidedBy" or "Actor": p.SetMaxLength(100); break;
                    case "DraftName" or "DisplayName" or "SuggestedName" or "StorageKey" or "ConfirmedName":
                        p.SetMaxLength(256); break;
                    case "CustomerNo" or "RequestedNo": p.SetMaxLength(50); break;
                    case "Reason": p.SetMaxLength(500); break;
                    case "ScopeNote" or "Error": p.SetMaxLength(1000); break;
                    case "Unit": p.SetMaxLength(64); break;
                }
            }
            return entity;
        }

        var b = Map<QqBatch>("BATCH", "BatchId",
            "State IN ('Collecting','Scanning','Reviewing','Closed') AND SelectedCount > 0 AND ManifestVersion > 0");
        b.HasIndex(x => x.BatchNo).IsUnique();
        b.HasIndex(x => new { x.Owner, x.UpdatedAt });
        b.Property(x => x.Owner).UseCollation("Latin1_General_100_BIN2");

        var h = Map<QqHeader>("HEADER", "DraftId", """
            CurrentStep BETWEEN 1 AND 6 AND ContentVersion > 0 AND
            ((State IN ('Editing','Deleted') AND ConfirmedVersion IS NULL AND ConfirmedHash IS NULL)
              OR (State IN ('Confirmed','Promoted') AND ConfirmedVersion IS NOT NULL AND ConfirmedVersion=ContentVersion
                  AND ConfirmedHash IS NOT NULL AND ConfirmedAt IS NOT NULL AND ConfirmedBy IS NOT NULL AND CurrentStep=6))
            AND (State <> 'Promoted' OR (PromotedFabh IS NOT NULL AND PromotedAt IS NOT NULL AND HeaderSnapshotJson IS NOT NULL))
            """);
        h.HasOne<QqBatch>().WithMany().HasForeignKey(x => x.BatchId);
        h.HasAlternateKey(x => new { x.BatchId, x.DraftId });
        h.HasIndex(x => x.DraftNo).IsUnique();
        h.HasIndex(x => new { x.BatchId, x.State, x.UpdatedAt });
        h.Property(x => x.PromotedFabh).HasColumnType("char(20)");
        h.HasIndex(x => x.PromotedFabh).HasFilter("[PromotedFabh] IS NOT NULL");

        var f = Map<QqFile>("FILE", "FileId", """
            FileVersion > 0 AND ByteLength > 0 AND Disposition IN ('Pending','Include','Exclude')
            AND ParseState IN ('Pending','Running','Complete','Failed')
            AND (ParseState <> 'Running' OR (RunId IS NOT NULL AND LeaseUntil IS NOT NULL))
            AND (Disposition <> 'Include' OR (ParseState='Complete' AND SheetCount IS NOT NULL AND SheetCount>0 AND Sha256 IS NOT NULL))
            AND (Disposition <> 'Exclude' OR Reason IS NOT NULL)
            """);
        f.HasOne<QqBatch>().WithMany().HasForeignKey(x => x.BatchId);
        f.HasAlternateKey(x => new { x.BatchId, x.FileId });
        f.Property(x => x.OriginalName).HasMaxLength(512);
        f.HasIndex(x => new { x.BatchId, x.SelectionKey, x.FileVersion }).IsUnique();
        f.HasIndex(x => new { x.BatchId, x.SelectionKey }).IsUnique().HasFilter("[IsCurrent] = 1");
        f.HasIndex(x => new { x.BatchId, x.Sha256 });
        f.HasIndex(x => new { x.BatchId, x.IsCurrent, x.Disposition });

        var s = Map<QqSheet>("SHEET", "SheetId",
            "SheetNo > 0 AND NonEmptyCount >= 0 AND Disposition IN ('Pending','Include','Exclude')");
        s.Property(x => x.OriginalName).HasMaxLength(255);
        s.HasOne<QqFile>().WithMany().HasForeignKey(x => new { x.BatchId, x.FileId })
            .HasPrincipalKey(x => new { x.BatchId, x.FileId });
        s.HasAlternateKey(x => new { x.BatchId, x.SheetId });
        s.HasIndex(x => new { x.FileId, x.SheetNo }).IsUnique();

        var r = Map<QqSourceRow>("SOURCE_ROW", "SourceRowId", "ExcelRowNo > 0");
        r.HasOne<QqSheet>().WithMany().HasForeignKey(x => new { x.BatchId, x.SheetId })
            .HasPrincipalKey(x => new { x.BatchId, x.SheetId });
        r.HasAlternateKey(x => new { x.BatchId, x.SourceRowId });
        r.HasIndex(x => new { x.SheetId, x.ExcelRowNo }).IsUnique();

        var g = Map<QqGroup>("GROUP", "GroupId", "ParentGroupId IS NULL OR ParentGroupId <> GroupId");
        g.HasOne<QqHeader>().WithMany().HasForeignKey(x => new { x.BatchId, x.DraftId })
            .HasPrincipalKey(x => new { x.BatchId, x.DraftId });
        g.HasAlternateKey(x => new { x.BatchId, x.DraftId, x.GroupId });
        g.HasOne<QqGroup>().WithMany().HasForeignKey(x => new { x.BatchId, x.DraftId, x.ParentGroupId })
            .HasPrincipalKey(x => new { x.BatchId, x.DraftId, x.GroupId });

        var a = Map<QqDecision>("ROW_DECISION", "SourceRowId", """
            Disposition IN ('Pending','Include','Exclude','NonDetail') AND QtyMode IN ('Unknown','PerUnit','Total')
            AND (Disposition NOT IN ('Exclude','NonDetail') OR Reason IS NOT NULL)
            AND (Disposition <> 'Include' OR (InputQty IS NOT NULL AND InputQty>0 AND ExpectedUnits IS NOT NULL
                AND ExpectedUnits>0 AND QtyMode <> 'Unknown'))
            """);
        a.Property(x => x.SourceRowId).ValueGeneratedNever();
        a.HasOne<QqSourceRow>().WithOne().HasForeignKey<QqDecision>(x => new { x.BatchId, x.SourceRowId })
            .HasPrincipalKey<QqSourceRow>(x => new { x.BatchId, x.SourceRowId });
        a.HasOne<QqGroup>().WithMany().HasForeignKey(x => new { x.BatchId, x.DraftId, x.GroupId })
            .HasPrincipalKey(x => new { x.BatchId, x.DraftId, x.GroupId });
        a.HasAlternateKey(x => new { x.BatchId, x.DraftId, x.SourceRowId });
        a.HasIndex(x => new { x.DraftId, x.Disposition, x.ReviewState });

        var c = Map<QqCabinet>("CABINET", "CabinetId", "UnitIndex > 0 AND (Ktlx IS NULL OR Ktlx BETWEEN 1 AND 5)");
        c.HasOne<QqGroup>().WithMany().HasForeignKey(x => new { x.BatchId, x.DraftId, x.GroupId })
            .HasPrincipalKey(x => new { x.BatchId, x.DraftId, x.GroupId });
        c.HasOne<QqSheet>().WithMany().HasForeignKey(x => new { x.BatchId, x.SourceSheetId })
            .HasPrincipalKey(x => new { x.BatchId, x.SheetId });
        c.HasAlternateKey(x => new { x.BatchId, x.DraftId, x.CabinetId });
        c.HasIndex(x => new { x.DraftId, x.UnitSetId, x.UnitIndex }).IsUnique();
        c.Property(x => x.FormalUnitBm).HasColumnType("char(4)");

        var d = Map<QqDetail>("DETAIL", "DetailId", "Quantity > 0 AND (PurchaseFlag IS NULL OR PurchaseFlag IN (0,1))");
        d.HasOne<QqDecision>().WithMany().HasForeignKey(x => new { x.BatchId, x.DraftId, x.SourceRowId })
            .HasPrincipalKey(x => new { x.BatchId, x.DraftId, x.SourceRowId });
        d.HasOne<QqCabinet>().WithMany().HasForeignKey(x => new { x.BatchId, x.DraftId, x.CabinetId })
            .HasPrincipalKey(x => new { x.BatchId, x.DraftId, x.CabinetId });
        d.HasIndex(x => new { x.SourceRowId, x.CabinetId }).IsUnique();
        d.HasIndex(x => new { x.DraftId, x.CabinetId, x.SortOrder });
        d.Property(x => x.FormalBm).HasColumnType("char(12)");
        d.HasIndex(x => new { x.DraftId, x.FormalBm }).IsUnique().HasFilter("[FormalBm] IS NOT NULL");

        var l = Map<QqLog>("STEP_LOG", "LogId", "[Step] BETWEEN 1 AND 6");
        l.HasOne<QqHeader>().WithMany().HasForeignKey(x => new { x.BatchId, x.DraftId })
            .HasPrincipalKey(x => new { x.BatchId, x.DraftId });
        l.HasIndex(x => new { x.DraftId, x.OccurredAt });
        l.HasIndex(x => new { x.BatchId, x.RunId });
        var template = Map<QqTemplate>("TEMPLATE", "TemplateId", "[Version]>0");
        template.HasIndex(x => new { x.Owner, x.TemplateKey, x.Version }).IsUnique();
        template.HasIndex(x => new { x.Owner, x.LayoutHash, x.Enabled });

        foreach (var fk in model.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()))
            fk.DeleteBehavior = DeleteBehavior.NoAction;
    }
}
