using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace TransLogWebApp.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<AppUser, AppRole, int>(options)
{
    public DbSet<Company> Companies => Set<Company>();

    public DbSet<LoginLog> LoginLogs => Set<LoginLog>();

    public DbSet<Vehicle> Vehicles => Set<Vehicle>();

    public DbSet<DriverVehicleLink> DriverVehicleLinks => Set<DriverVehicleLink>();

    public DbSet<VehicleType> VehicleTypes => Set<VehicleType>();

    public DbSet<TrailerType> TrailerTypes => Set<TrailerType>();

    public DbSet<Trailer> Trailers => Set<Trailer>();

    public DbSet<VehicleTrailerLink> VehicleTrailerLinks => Set<VehicleTrailerLink>();

    public DbSet<Media> Media => Set<Media>();

    public DbSet<UploadKey> UploadKeys => Set<UploadKey>();

    public DbSet<QuickPick> QuickPicks => Set<QuickPick>();

    public DbSet<QuickPickUsage> QuickPickUsages => Set<QuickPickUsage>();

    public DbSet<GpsFix> GpsFixes => Set<GpsFix>();

    public DbSet<GpsFixAddress> GpsFixAddresses => Set<GpsFixAddress>();

    public DbSet<KnownPlace> KnownPlaces => Set<KnownPlace>();

    public DbSet<AddressLookupLog> AddressLookupLogs => Set<AddressLookupLog>();

    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();

    public DbSet<EventGroup> EventGroups => Set<EventGroup>();

    public DbSet<EventType> EventTypes => Set<EventType>();

    public DbSet<EventTypeCompany> EventTypeCompanies => Set<EventTypeCompany>();

    public DbSet<AiProvider> AiProviders => Set<AiProvider>();

    public DbSet<AiPrice> AiPrices => Set<AiPrice>();

    public DbSet<AiCall> AiCalls => Set<AiCall>();

    public DbSet<AiPrompt> AiPrompts => Set<AiPrompt>();

    public DbSet<DocumentType> DocumentTypes => Set<DocumentType>();

    public DbSet<DocumentTypeHistory> DocumentTypeHistories => Set<DocumentTypeHistory>();

    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();

    public DbSet<CompanyCheck> CompanyChecks => Set<CompanyCheck>();

    public DbSet<MediaJob> MediaJobs => Set<MediaJob>();

    public DbSet<MediaAnalysis> MediaAnalyses => Set<MediaAnalysis>();

    public DbSet<Document> Documents => Set<Document>();

    public DbSet<DocumentLine> DocumentLines => Set<DocumentLine>();

    public DbSet<DocumentMedia> DocumentMedia => Set<DocumentMedia>();

    public DbSet<DocumentLog> DocumentLogs => Set<DocumentLog>();

    public DbSet<Reading> Readings => Set<Reading>();

    public DbSet<CheckAnswer> CheckAnswers => Set<CheckAnswer>();

    public DbSet<Event> Events => Set<Event>();

    public DbSet<EventMedia> EventMedia => Set<EventMedia>();

    public DbSet<EventLog> EventLogs => Set<EventLog>();

    public DbSet<EventCheck> EventChecks => Set<EventCheck>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<Company>().HasIndex(c => c.Name).IsUnique();

        b.Entity<AppUser>(u =>
        {
            u.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            // A cell number belongs to one login across the whole platform.
            u.HasIndex(x => x.PhoneNumber).IsUnique().HasFilter("[PhoneNumber] IS NOT NULL");
        });

        // Types are kept by TransLog (system admin) and never deleted, only switched off.
        b.Entity<VehicleType>(t =>
        {
            t.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<TrailerType>(t =>
        {
            t.HasIndex(x => x.Name).IsUnique();
        });

        // System settings: one row per setting, the key is the primary key.
        b.Entity<SystemSetting>(s =>
        {
            s.HasKey(x => x.Key);
        });

        // Event groups and event types: one global list kept by TransLog (system admin), never deleted, only switched off.
        b.Entity<EventGroup>(g =>
        {
            g.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<EventType>(t =>
        {
            t.HasOne(x => x.Group).WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Restrict);
            t.HasIndex(x => x.Code).IsUnique();
            t.HasIndex(x => x.Name).IsUnique();
            t.HasIndex(x => x.GroupId);
        });

        // "Only for these companies": a type with no rows here is for every company.
        b.Entity<EventTypeCompany>(l =>
        {
            l.HasKey(x => new { x.EventTypeId, x.CompanyId });
            l.HasOne(x => x.EventType).WithMany().HasForeignKey(x => x.EventTypeId).OnDelete(DeleteBehavior.Cascade);
            l.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            l.HasIndex(x => x.CompanyId);
        });

        b.Entity<Vehicle>(v =>
        {
            v.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            // Deleting a user (only possible if he never logged in) leaves his trucks without a manager.
            v.HasOne(x => x.Manager).WithMany().HasForeignKey(x => x.ManagerId).OnDelete(DeleteBehavior.SetNull);
            v.HasOne(x => x.VehicleType).WithMany().HasForeignKey(x => x.VehicleTypeId).OnDelete(DeleteBehavior.Restrict);
            // The same registration cannot be used twice in one company.
            v.HasIndex(x => new { x.CompanyId, x.RegistrationNo }).IsUnique();
        });

        b.Entity<Trailer>(t =>
        {
            t.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            t.HasOne(x => x.TrailerType).WithMany().HasForeignKey(x => x.TrailerTypeId).OnDelete(DeleteBehavior.Restrict);
            // The same registration cannot be used twice in one company.
            t.HasIndex(x => new { x.CompanyId, x.RegistrationNo }).IsUnique();
        });

        b.Entity<VehicleTrailerLink>(l =>
        {
            l.HasOne(x => x.Vehicle).WithMany().HasForeignKey(x => x.VehicleId).OnDelete(DeleteBehavior.Restrict);
            l.HasOne(x => x.Trailer).WithMany().HasForeignKey(x => x.TrailerId).OnDelete(DeleteBehavior.Restrict);
            l.HasIndex(x => x.CompanyId);
            // One trailer at a time per vehicle, and one vehicle at a time per trailer (a link is open while UnlinkedAt is empty).
            l.HasIndex(x => x.VehicleId).IsUnique().HasFilter("[UnlinkedAt] IS NULL").HasDatabaseName("IX_VehicleTrailerLinks_OpenVehicle");
            l.HasIndex(x => x.TrailerId).IsUnique().HasFilter("[UnlinkedAt] IS NULL").HasDatabaseName("IX_VehicleTrailerLinks_OpenTrailer");
        });

        b.Entity<DriverVehicleLink>(l =>
        {
            l.HasOne(x => x.Driver).WithMany().HasForeignKey(x => x.DriverId).OnDelete(DeleteBehavior.Restrict);
            l.HasOne(x => x.Vehicle).WithMany().HasForeignKey(x => x.VehicleId).OnDelete(DeleteBehavior.Restrict);
            l.HasIndex(x => x.CompanyId);
            // One open link per driver and one per vehicle (a link is open while UnlinkedAt is empty).
            l.HasIndex(x => x.DriverId).IsUnique().HasFilter("[UnlinkedAt] IS NULL").HasDatabaseName("IX_DriverVehicleLinks_OpenDriver");
            l.HasIndex(x => x.VehicleId).IsUnique().HasFilter("[UnlinkedAt] IS NULL").HasDatabaseName("IX_DriverVehicleLinks_OpenVehicle");
        });

        b.Entity<Media>(m =>
        {
            m.HasOne(x => x.Driver).WithMany().HasForeignKey(x => x.DriverId).OnDelete(DeleteBehavior.Restrict);
            m.HasOne(x => x.Vehicle).WithMany().HasForeignKey(x => x.VehicleId).OnDelete(DeleteBehavior.Restrict);
            // The same item sent twice by one driver is stored once.
            m.HasIndex(x => new { x.DriverId, x.ClientId }).IsUnique();
            m.HasIndex(x => new { x.CompanyId, x.CapturedAt });
            m.HasIndex(x => new { x.VehicleId, x.CapturedAt });
            // Part 10d: to find a picture the company already has (not unique: older doubles stay).
            m.HasIndex(x => new { x.CompanyId, x.FileHash });
            m.HasIndex(x => new { x.CompanyId, x.SourceHash });
            m.Property(x => x.FileHash).HasMaxLength(64);
            m.Property(x => x.SourceHash).HasMaxLength(64);
            m.Property(x => x.FilePath).HasMaxLength(200);
            m.Property(x => x.ThumbPath).HasMaxLength(200);
            m.Property(x => x.ContentType).HasMaxLength(50);
            m.Property(x => x.ContextText).HasMaxLength(2000);
            m.Property(x => x.AppVersion).HasMaxLength(40);
            // Part 6d: picks are never deleted, so the link always holds.
            m.HasOne(x => x.QuickPick).WithMany().HasForeignKey(x => x.QuickPickId).OnDelete(DeleteBehavior.Restrict);
            m.Property(x => x.QuickPickText).HasMaxLength(QuickPick.MaxText);
            // GPS upgrade: the item points at its fixes in the GPS log.
            m.HasOne<GpsFix>().WithMany().HasForeignKey(x => x.CaptureGpsFixId).OnDelete(DeleteBehavior.Restrict);
            m.HasOne<GpsFix>().WithMany().HasForeignKey(x => x.ExifGpsFixId).OnDelete(DeleteBehavior.Restrict);
            // Part 8a: the timeline worker looks for analysed items per vehicle.
            m.HasIndex(x => new { x.VehicleId, x.Status });
        });

        // GPS upgrade: one log for all GPS. Many rows per vehicle per day, so the indexes follow the questions asked.
        b.Entity<GpsFix>(g =>
        {
            g.HasOne(x => x.Driver).WithMany().HasForeignKey(x => x.DriverId).OnDelete(DeleteBehavior.Restrict);
            g.HasOne(x => x.Vehicle).WithMany().HasForeignKey(x => x.VehicleId).OnDelete(DeleteBehavior.Restrict);
            g.HasIndex(x => new { x.DriverId, x.RecordedAt });
            g.HasIndex(x => new { x.VehicleId, x.RecordedAt });
            g.HasIndex(x => new { x.CompanyId, x.RecordedAt });
            g.HasIndex(x => x.MediaId);
            // A fix re-sent by a device is stored once.
            g.HasIndex(x => new { x.DriverId, x.ClientFixId }).IsUnique().HasFilter("[ClientFixId] IS NOT NULL");
        });

        // Address resolution is derived data; GPS facts remain immutable. KnownPlaces is platform-wide.
        b.Entity<GpsFixAddress>(a =>
        {
            a.HasKey(x => x.GpsFixId);
            a.HasOne(x => x.GpsFix).WithOne().HasForeignKey<GpsFixAddress>(x => x.GpsFixId).OnDelete(DeleteBehavior.Cascade);
            a.Property(x => x.Address).HasMaxLength(300);
            a.Property(x => x.LastError).HasMaxLength(600);
            a.HasIndex(x => new { x.Status, x.NextAttemptAt });
        });
        b.Entity<AddressLookupLog>(l =>
        {
            l.Property(x => x.Address).HasMaxLength(300);
            l.Property(x => x.Trail).HasMaxLength(600);
            l.HasIndex(x => x.At);
            l.HasIndex(x => x.GpsFixId);
        });
        b.Entity<KnownPlace>(p =>
        {
            p.Property(x => x.Address).HasMaxLength(300).IsRequired();
            p.Property(x => x.Latitude).HasPrecision(9, 6);
            p.Property(x => x.Longitude).HasPrecision(9, 6);
            p.HasIndex(x => new { x.Latitude, x.Longitude, x.FoundAt });
        });

        // Part 6d: quick picks, one list per company and media kind.
        b.Entity<QuickPick>(q =>
        {
            q.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            q.Property(x => x.Text).HasMaxLength(QuickPick.MaxText);
            q.HasIndex(x => new { x.CompanyId, x.Kind, x.Text }).IsUnique();
        });

        b.Entity<QuickPickUsage>(u =>
        {
            u.HasKey(x => new { x.QuickPickId, x.DriverId });
            u.HasOne(x => x.QuickPick).WithMany().HasForeignKey(x => x.QuickPickId).OnDelete(DeleteBehavior.Cascade);
            u.HasIndex(x => x.DriverId);
        });

        b.Entity<UploadKey>(k =>
        {
            k.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            k.HasIndex(x => x.KeyHash).IsUnique();
            k.Property(x => x.KeyHash).HasMaxLength(64);
            k.Property(x => x.DeviceInfo).HasMaxLength(300);
        });

        // Part 7a1: AI providers, their prices and the AI call log. Platform tables (no company), kept by TransLog.
        b.Entity<AiProvider>(p =>
        {
            p.HasIndex(x => x.Key).IsUnique();
        });

        b.Entity<AiPrice>(p =>
        {
            p.HasOne(x => x.AiProvider).WithMany().HasForeignKey(x => x.AiProviderId).OnDelete(DeleteBehavior.Restrict);
            p.HasIndex(x => new { x.AiProviderId, x.Model, x.EffectiveFrom });
            p.Property(x => x.InputPerM).HasPrecision(18, 8);
            p.Property(x => x.CachedInputPerM).HasPrecision(18, 8);
            p.Property(x => x.OutputPerM).HasPrecision(18, 8);
            p.Property(x => x.OffPeakInputPerM).HasPrecision(18, 8);
            p.Property(x => x.OffPeakCachedPerM).HasPrecision(18, 8);
            p.Property(x => x.OffPeakOutputPerM).HasPrecision(18, 8);
        });

        b.Entity<AiCall>(c =>
        {
            c.HasOne<AiProvider>().WithMany().HasForeignKey(x => x.AiProviderId).OnDelete(DeleteBehavior.Restrict);
            c.HasIndex(x => x.At);
            c.HasIndex(x => new { x.PromptKey, x.At });
            c.HasIndex(x => x.MediaId);
            c.HasIndex(x => new { x.CompanyId, x.At });
            c.Property(x => x.CostUsd).HasPrecision(18, 8);
            c.Property(x => x.UsdToZar).HasPrecision(18, 4);
            c.Property(x => x.CostZar).HasPrecision(18, 8);
        });

        // Part 7a2: prompts (every version kept, one active per key), document types and the companies' photo checks.
        b.Entity<AiPrompt>(p =>
        {
            p.HasIndex(x => new { x.Key, x.Version }).IsUnique();
            p.HasIndex(x => x.Key).IsUnique().HasFilter("[IsActive] = 1").HasDatabaseName("IX_AiPrompts_ActiveKey");
        });

        b.Entity<DocumentType>(t =>
        {
            t.HasIndex(x => x.Key).IsUnique();
            t.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<ExpenseCategory>(c => c.HasIndex(x => x.Name).IsUnique());

        b.Entity<DocumentTypeHistory>(h =>
        {
            h.HasOne<DocumentType>().WithMany().HasForeignKey(x => x.DocumentTypeId).OnDelete(DeleteBehavior.Cascade);
            h.HasIndex(x => new { x.DocumentTypeId, x.Version }).IsUnique();
        });

        b.Entity<CompanyCheck>(c =>
        {
            c.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            c.HasOne(x => x.DocumentType).WithMany().HasForeignKey(x => x.DocumentTypeId).OnDelete(DeleteBehavior.Restrict);
            c.HasOne(x => x.EventType).WithMany().HasForeignKey(x => x.EventTypeId).OnDelete(DeleteBehavior.Restrict);
            c.HasOne(x => x.NeedDocumentType).WithMany().HasForeignKey(x => x.NeedDocumentTypeId).OnDelete(DeleteBehavior.Restrict);
            c.HasIndex(x => new { x.CompanyId, x.IsActive });
            // Part 9a: a check of the event kinds (document, reading, photo or video) is always for an event type.
            c.ToTable(t => t.HasCheckConstraint("CK_CompanyChecks_EventKinds", "[Kind] = 0 OR [EventTypeId] IS NOT NULL"));
            // Exactly one of the two: a check is for a document type or for an event type.
            c.ToTable(t => t.HasCheckConstraint("CK_CompanyChecks_OneTarget",
                "([DocumentTypeId] IS NULL AND [EventTypeId] IS NOT NULL) OR ([DocumentTypeId] IS NOT NULL AND [EventTypeId] IS NULL)"));
        });

        // Part 7a3: the AI queue and what the AI found. Deleting a media item removes its job and analyses, and with
        // them its documents (and lines), readings and check answers (one cascade path each).
        b.Entity<MediaJob>(j =>
        {
            j.HasOne(x => x.Media).WithMany().HasForeignKey(x => x.MediaId).OnDelete(DeleteBehavior.Cascade);
            j.HasIndex(x => new { x.MediaId, x.JobType }).IsUnique();
            j.HasIndex(x => new { x.State, x.CapturedAt });
            j.HasIndex(x => new { x.CompanyId, x.State });
        });

        b.Entity<MediaAnalysis>(a =>
        {
            a.HasOne(x => x.Media).WithMany().HasForeignKey(x => x.MediaId).OnDelete(DeleteBehavior.Cascade);
            a.HasIndex(x => x.MediaId).IsUnique().HasFilter("[IsCurrent] = 1").HasDatabaseName("IX_MediaAnalyses_Current");
            a.HasIndex(x => new { x.CompanyId, x.CreatedAt });
            a.HasIndex(x => x.CreatedAt);
            a.Property(x => x.CostUsd).HasPrecision(18, 8);
            a.Property(x => x.CostZar).HasPrecision(18, 8);
        });

        b.Entity<Document>(d =>
        {
            d.HasOne(x => x.MediaAnalysis).WithMany().HasForeignKey(x => x.MediaAnalysisId).OnDelete(DeleteBehavior.Cascade);
            d.HasIndex(x => x.MediaId);
            d.HasIndex(x => new { x.CompanyId, x.DocType, x.DocDate });
            d.HasIndex(x => x.VehicleId);
            foreach (var n in new[] { "Money1", "Money2", "Money3", "Money4", "Money5", "Money6" })
                d.Property<decimal?>(n).HasPrecision(18, 2);
            foreach (var n in new[] { "Num1", "Num2", "Num3", "Num4", "Num5", "Num6", "Num7", "Num8" })
                d.Property<decimal?>(n).HasPrecision(18, 3);
        });

        b.Entity<DocumentLine>(l =>
        {
            l.HasOne(x => x.Document).WithMany(x => x.Lines).HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
            l.HasIndex(x => new { x.DocumentId, x.LineNo });
            l.Property(x => x.Qty).HasPrecision(18, 3);
            l.Property(x => x.UnitPrice).HasPrecision(18, 4);
            l.Property(x => x.Discount).HasPrecision(18, 2);
            l.Property(x => x.Vat).HasPrecision(18, 2);
            l.Property(x => x.LineTotal).HasPrecision(18, 2);
        });

        // Part 10a: the photos of a document. Deleting a document drops its links; a photo still in a document cannot be
        // deleted on its own (SQL Server allows only one cascade path from Media), so the delete pages remove the links first.
        b.Entity<DocumentMedia>(l =>
        {
            l.ToTable("DocumentMedia");
            l.HasOne(x => x.Document).WithMany(x => x.Photos).HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
            l.HasOne(x => x.Media).WithMany().HasForeignKey(x => x.MediaId).OnDelete(DeleteBehavior.NoAction);
            l.HasIndex(x => new { x.DocumentId, x.MediaId }).IsUnique();
            l.HasIndex(x => x.MediaId);
        });

        // Part 10b: a document's history. No link to the document: the history stays when it is removed.
        b.Entity<DocumentLog>(l =>
        {
            l.HasIndex(x => new { x.DocumentId, x.Id });
            l.HasIndex(x => new { x.CompanyId, x.CreatedAt });
        });

        b.Entity<Reading>(r =>
        {
            r.HasOne(x => x.MediaAnalysis).WithMany().HasForeignKey(x => x.MediaAnalysisId).OnDelete(DeleteBehavior.Cascade);
            r.HasIndex(x => x.MediaId);
            r.HasIndex(x => new { x.VehicleId, x.ReadingType, x.ReadAt });
            r.Property(x => x.Value).HasPrecision(18, 3);
        });

        b.Entity<CheckAnswer>(c =>
        {
            c.HasOne(x => x.MediaAnalysis).WithMany().HasForeignKey(x => x.MediaAnalysisId).OnDelete(DeleteBehavior.Cascade);
            c.HasOne(x => x.CompanyCheck).WithMany().HasForeignKey(x => x.CompanyCheckId).OnDelete(DeleteBehavior.Restrict);
            c.HasIndex(x => x.MediaId);
            c.HasIndex(x => x.CompanyCheckId);
        });

        // Part 8a: the event timeline. Events are derived from the media and can be rebuilt; the log keeps every decision.
        b.Entity<Event>(e =>
        {
            e.HasOne(x => x.Vehicle).WithMany().HasForeignKey(x => x.VehicleId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Driver).WithMany().HasForeignKey(x => x.DriverId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.EventType).WithMany().HasForeignKey(x => x.EventTypeId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.VehicleId, x.FirstAt });
            e.HasIndex(x => new { x.VehicleId, x.Status });
            e.HasIndex(x => new { x.DriverId, x.FirstAt });
            e.HasIndex(x => new { x.CompanyId, x.FirstAt });
            e.HasIndex(x => new { x.CompanyId, x.ChecksMissing });
        });

        // Part 9a: how each company check stands on each event. Goes with its event (a rebuild removes and remakes them).
        b.Entity<EventCheck>(c =>
        {
            c.HasOne(x => x.Event).WithMany(x => x.Checks).HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Cascade);
            c.HasOne(x => x.CompanyCheck).WithMany().HasForeignKey(x => x.CompanyCheckId).OnDelete(DeleteBehavior.Restrict);
            c.HasIndex(x => new { x.EventId, x.CompanyCheckId }).IsUnique();
        });

        b.Entity<EventMedia>(l =>
        {
            l.HasOne(x => x.Event).WithMany(x => x.Media).HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Cascade);
            l.HasOne(x => x.Media).WithMany().HasForeignKey(x => x.MediaId).OnDelete(DeleteBehavior.Cascade);
            l.HasIndex(x => x.MediaId).IsUnique();
        });

        b.Entity<EventLog>(l =>
        {
            l.HasOne(x => x.Event).WithMany().HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.SetNull);
            l.HasIndex(x => new { x.VehicleId, x.CreatedAt });
            l.HasIndex(x => x.MediaId);
        });

        b.Entity<LoginLog>(l =>
        {
            l.HasIndex(x => x.At);
            l.HasIndex(x => x.UserId);
        });
    }
}

/// <summary>Used only by the "Add migration" workflow (dotnet ef). It never connects to this server.</summary>
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=.;Database=TransLog_Design;Trusted_Connection=True;TrustServerCertificate=True",
                sql => sql.UseCompatibilityLevel(160))
            .Options;
        return new AppDbContext(options);
    }
}
