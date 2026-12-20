
using Microsoft.EntityFrameworkCore;
using Shared.Infrastructure.Outbox;

namespace Identity.Api.Data;

public class IdentityDbContext(DbContextOptions<IdentityDbContext> options)
    : DbContext(options), IOutboxDbContext
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Profile> Profiles => Set<Profile>();
    public DbSet<EmailOtp> EmailOtps => Set<EmailOtp>();
    public DbSet<UserSkill> UserSkills => Set<UserSkill>();
    public DbSet<UserExperience> UserExperiences => Set<UserExperience>();
    public DbSet<UserEducation> UserEducations => Set<UserEducation>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.HasIndex(x => x.Email).IsUnique();
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.Role).HasMaxLength(20);
            e.Property(x => x.Status).HasMaxLength(30);
            e.HasOne(x => x.Profile).WithOne().HasForeignKey<Profile>(p => p.UserId);
        });

        b.Entity<Profile>(e =>
        {
            e.Property(x => x.FullName).HasMaxLength(100);

            e.Property(x => x.DesiredBudgetMin)
                .HasPrecision(18, 2);

            e.Property(x => x.DesiredBudgetMax)
                .HasPrecision(18, 2);
        });

        b.Entity<EmailOtp>().HasIndex(x => x.UserId);

        b.Entity<UserSkill>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => x.UserId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<UserExperience>(e =>
        {
            e.Property(x => x.Company).HasMaxLength(200);
            e.Property(x => x.Position).HasMaxLength(200);
            e.Property(x => x.StartDate).HasMaxLength(7);
            e.Property(x => x.EndDate).HasMaxLength(7);
            e.Property(x => x.Description).HasMaxLength(1500);
            e.HasIndex(x => x.UserId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<UserEducation>(e =>
        {
            e.Property(x => x.School).HasMaxLength(200);
            e.Property(x => x.Major).HasMaxLength(200);
            e.Property(x => x.Degree).HasMaxLength(100);
            e.HasIndex(x => x.UserId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<OutboxMessage>(e =>
        {
            e.Property(x => x.EventType).HasMaxLength(100);
            e.HasIndex(x => x.PublishedAt);
        });
    }
}
