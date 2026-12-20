using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Intake.Api.Persistence;

public sealed class IntakeDbContext(DbContextOptions<IntakeDbContext> options) : DbContext(options)
{
    internal const string OrderKeyIndexName = "UX_AssessmentRequests_Corporation_Order";
    private const string Exact = "Latin1_General_100_BIN2";

    public DbSet<Corporation> Corporations => Set<Corporation>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<Country> Countries => Set<Country>();
    public DbSet<CorporationCountry> CorporationCountries => Set<CorporationCountry>();
    public DbSet<CorporationExpertDamageType> CorporationExpertDamageTypes => Set<CorporationExpertDamageType>();
    public DbSet<AssessmentRequest> AssessmentRequests => Set<AssessmentRequest>();
    public DbSet<AssessmentAudit> AssessmentAudits => Set<AssessmentAudit>();
    public DbSet<OutboxEvent> OutboxEvents => Set<OutboxEvent>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>().HavePrecision(7);
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("dbo");

        model.Entity<Corporation>(entity =>
        {
            entity.ToTable("Corporations");
            entity.HasKey(x => x.CorporationId);
            entity.Property(x => x.CorporationId).UseIdentityColumn();
            entity.Property(x => x.Name).HasMaxLength(120);
            entity.Property(x => x.WebhookUrl).HasMaxLength(2048);
            entity.Property(x => x.LastIntakeSeq).HasDefaultValue(0L);
        });

        model.Entity<ApiKey>(entity =>
        {
            entity.ToTable("ApiKeys");
            entity.HasKey(x => x.KeyDigest);
            entity.Property(x => x.KeyDigest).HasColumnType("binary(32)");
            entity.HasOne(x => x.Corporation).WithMany().HasForeignKey(x => x.CorporationId).OnDelete(DeleteBehavior.NoAction);
        });

        model.Entity<Country>(entity =>
        {
            entity.ToTable("Countries");
            entity.HasKey(x => x.CountryCode);
            entity.Property(x => x.CountryCode).HasMaxLength(2).UseCollation(Exact);
            entity.Property(x => x.Currency).HasMaxLength(3).UseCollation(Exact);
            entity.Property(x => x.ExpertThreshold).HasPrecision(28, 2);
        });

        model.Entity<CorporationCountry>(entity =>
        {
            entity.ToTable("CorporationCountries");
            entity.HasKey(x => new { x.CorporationId, x.CountryCode });
            entity.Property(x => x.CountryCode).HasMaxLength(2).UseCollation(Exact);
            entity.Property(x => x.ExpertThresholdOverride).HasPrecision(28, 2);
            entity.HasOne<Corporation>().WithMany(x => x.Countries).HasForeignKey(x => x.CorporationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne(x => x.Country).WithMany().HasForeignKey(x => x.CountryCode).OnDelete(DeleteBehavior.NoAction);
        });

        model.Entity<CorporationExpertDamageType>(entity =>
        {
            entity.ToTable("CorporationExpertDamageTypes");
            entity.HasKey(x => new { x.CorporationId, x.DamageType });
            entity.Property(x => x.DamageType).HasMaxLength(32).UseCollation(Exact);
            entity.HasOne<Corporation>().WithMany(x => x.ExpertDamageTypes).HasForeignKey(x => x.CorporationId).OnDelete(DeleteBehavior.NoAction);
        });

        model.Entity<AssessmentRequest>(entity =>
        {
            entity.ToTable("AssessmentRequests");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.HasAlternateKey(x => new { x.CorporationId, x.Id });
            entity.HasOne<Corporation>().WithMany().HasForeignKey(x => x.CorporationId).OnDelete(DeleteBehavior.NoAction);
            // Put the tenant in EF's UPDATE predicate as well as in every API read.
            entity.Property(x => x.CorporationId).IsConcurrencyToken();
            entity.Property(x => x.Version).IsRowVersion();
            entity.Property(x => x.ExternalOrderId).HasMaxLength(64).UseCollation(Exact);
            entity.Property(x => x.CountryCode).HasMaxLength(2).UseCollation(Exact);
            entity.Property(x => x.Currency).HasMaxLength(3).UseCollation(Exact);
            entity.Property(x => x.DamageType).HasMaxLength(32).UseCollation(Exact);
            entity.Property(x => x.EstimatedDamageAmount).HasPrecision(28, 2);
            entity.Property(x => x.Status).HasMaxLength(32).UseCollation(Exact);
            entity.Property(x => x.Route).HasMaxLength(32).UseCollation(Exact);
            entity.Property(x => x.RoutingReason).HasMaxLength(64).UseCollation(Exact);
            entity.HasIndex(x => new { x.CorporationId, x.ExternalOrderId }).IsUnique().HasDatabaseName(OrderKeyIndexName);
            entity.HasIndex(x => new { x.CorporationId, x.IntakeSeq }).IsUnique().HasDatabaseName("UX_AssessmentRequests_Corporation_Seq");
            entity.HasIndex(x => new { x.CorporationId, x.CreatedAtUtc, x.IntakeSeq }).IsDescending(false, true, true)
                .HasDatabaseName("IX_AssessmentRequests_List");
        });

        model.Entity<AssessmentAudit>(entity =>
        {
            entity.ToTable("AssessmentAudits");
            entity.HasKey(x => new { x.CorporationId, x.RequestId, x.Revision });
            entity.HasOne<AssessmentRequest>().WithMany().HasForeignKey(x => new { x.CorporationId, x.RequestId })
                .HasPrincipalKey(x => new { x.CorporationId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            entity.Property(x => x.Trigger).HasMaxLength(32).UseCollation(Exact);
            entity.Property(x => x.StatusBefore).HasMaxLength(32).UseCollation(Exact);
            entity.Property(x => x.StatusAfter).HasMaxLength(32).UseCollation(Exact);
            entity.Property(x => x.RouteBefore).HasMaxLength(32).UseCollation(Exact);
            entity.Property(x => x.RouteAfter).HasMaxLength(32).UseCollation(Exact);
        });

        model.Entity<OutboxEvent>(entity =>
        {
            entity.ToTable("OutboxEvents");
            entity.HasKey(x => x.EventId);
            entity.Property(x => x.EventId).ValueGeneratedNever();
            entity.HasOne<AssessmentAudit>().WithOne()
                .HasForeignKey<OutboxEvent>(x => new { x.CorporationId, x.RequestId, x.Revision })
                .OnDelete(DeleteBehavior.NoAction);
            entity.Property(x => x.EventType).HasMaxLength(64).UseCollation(Exact);
            entity.Property(x => x.State).HasMaxLength(24).UseCollation(Exact);
            entity.Property(x => x.TargetUrl).HasMaxLength(2048);
            entity.Property(x => x.LastErrorCode).HasMaxLength(64);
            entity.HasIndex(x => new { x.State, x.NextAttemptAtUtc, x.CorporationId }).HasDatabaseName("IX_OutboxEvents_Due");
            entity.HasIndex(x => new { x.State, x.LeaseUntilUtc, x.CorporationId }).HasDatabaseName("IX_OutboxEvents_Lease");
        });
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc))
    {
    }
}
