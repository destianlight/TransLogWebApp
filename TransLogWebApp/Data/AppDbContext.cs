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

    public DbSet<Media> Media => Set<Media>();

    public DbSet<UploadKey> UploadKeys => Set<UploadKey>();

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

        b.Entity<Vehicle>(v =>
        {
            v.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            // Deleting a user (only possible if he never logged in) leaves his trucks without a manager.
            v.HasOne(x => x.Manager).WithMany().HasForeignKey(x => x.ManagerId).OnDelete(DeleteBehavior.SetNull);
            // The same registration cannot be used twice in one company.
            v.HasIndex(x => new { x.CompanyId, x.RegistrationNo }).IsUnique();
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
            m.Property(x => x.FilePath).HasMaxLength(200);
            m.Property(x => x.ThumbPath).HasMaxLength(200);
            m.Property(x => x.ContentType).HasMaxLength(50);
            m.Property(x => x.ContextText).HasMaxLength(2000);
            m.Property(x => x.AppVersion).HasMaxLength(40);
        });

        b.Entity<UploadKey>(k =>
        {
            k.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            k.HasIndex(x => x.KeyHash).IsUnique();
            k.Property(x => x.KeyHash).HasMaxLength(64);
            k.Property(x => x.DeviceInfo).HasMaxLength(300);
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
