using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace TransLogWebApp.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<AppUser, AppRole, int>(options)
{
    public DbSet<Company> Companies => Set<Company>();

    public DbSet<LoginLog> LoginLogs => Set<LoginLog>();

    public DbSet<Vehicle> Vehicles => Set<Vehicle>();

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
