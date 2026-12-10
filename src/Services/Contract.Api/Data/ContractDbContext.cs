using Microsoft.EntityFrameworkCore;
using Shared.Infrastructure.Outbox;
namespace Contract.Api.Data;

public class ContractDbContext(DbContextOptions<ContractDbContext> options) : DbContext(options), IOutboxDbContext
{
    public DbSet<AcceptedApplication> AcceptedApplications => Set<AcceptedApplication>();
    public DbSet<ContractEntity> Contracts => Set<ContractEntity>();
    public DbSet<ContractVersion> ContractVersions => Set<ContractVersion>();
    public DbSet<Milestone> Milestones => Set<Milestone>();
    public DbSet<ProgressUpdate> ProgressUpdates => Set<ProgressUpdate>();
    public DbSet<Submission> Submissions => Set<Submission>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<ContractCase> Cases => Set<ContractCase>();
    public DbSet<ContractFinancialReceipt> FinancialReceipts => Set<ContractFinancialReceipt>();

    internal Task LockContractAsync(Guid id, CancellationToken ct) => Database.IsSqlServer()
        ? Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = {$"Contract.Finance:{id:D}"},
                @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;
            IF @result < 0 THROW 51002, N'Không lấy được khóa xử lý hợp đồng.', 1;
            """, ct)
        : Task.CompletedTask;

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Khóa Guid do code tự sinh: bắt buộc ValueGeneratedNever để EF coi thực thể mới thêm vào danh sách là Added (không phải Modified)
        b.Entity<ContractEntity>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<ContractVersion>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<Milestone>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<ProgressUpdate>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<Submission>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<AcceptedApplication>().HasKey(x => x.ApplicationId);
        b.Entity<ContractEntity>(e =>
        {
            e.ToTable("Contracts");
            e.HasIndex(x => x.ApplicationId).IsUnique();               // BR-05
            e.HasIndex(x => new { x.Status, x.ExpiresAt });
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.TotalAmount).HasPrecision(18, 2);
            e.Property(x => x.DepositAmount).HasPrecision(18, 2);
            e.Property(x => x.FeeRate).HasPrecision(5, 4);
            e.Property(x => x.DepositRate).HasPrecision(5, 4);
            e.HasMany(x => x.Milestones).WithOne(m => m.Contract).HasForeignKey(m => m.ContractId);
            e.HasMany(x => x.Versions).WithOne().HasForeignKey(v => v.ContractId);
        });
        b.Entity<ContractVersion>().HasIndex(x => new { x.ContractId, x.Version }).IsUnique();
        b.Entity<Milestone>(e =>
        {
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.HasMany(x => x.Updates).WithOne().HasForeignKey(u => u.MilestoneId);
            e.HasMany(x => x.Submissions).WithOne().HasForeignKey(s => s.MilestoneId);
        });
        b.Entity<OutboxMessage>().HasKey(x => x.Id);
        b.Entity<ContractFinancialReceipt>().HasKey(x => x.EventId);
        b.Entity<ContractCase>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasIndex(x => x.ContractId).IsUnique().HasFilter("[IsOpen] = 1");
            e.HasOne(x => x.Contract).WithMany().HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Entries).WithOne().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<ContractCaseEntry>().Property(x => x.Id).ValueGeneratedNever();
    }
}
