using Microsoft.EntityFrameworkCore;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

/// <summary>Small administrative metadata only. Flyway owns the PostgreSQL schema.</summary>
/// <summary>
/// Represents the Entity Framework Core database context for market series, including providers, series, and maintenance records.
public sealed class MarketSeriesDbContext(DbContextOptions<MarketSeriesDbContext> options) : DbContext(options)
{
    internal DbSet<MarketSeriesProviderRow> Providers => Set<MarketSeriesProviderRow>();
    internal DbSet<MarketSeriesRow> Series => Set<MarketSeriesRow>();
    internal DbSet<MarketSeriesMaintenanceRow> Maintenance => Set<MarketSeriesMaintenanceRow>();

    /// <summary>
    /// Configures the entity mappings for the market series database context.
    /// </summary>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var provider = modelBuilder.Entity<MarketSeriesProviderRow>();
        provider.ToTable("providers");
        provider.HasKey(row => row.Id);
        provider.HasAlternateKey(row => new { row.Id, row.Code });
        provider.Property(row => row.Id).HasColumnName("id");
        provider.Property(row => row.Code).HasColumnName("code");

        var series = modelBuilder.Entity<MarketSeriesRow>();
        series.ToTable("market_data_series");
        series.HasKey(row => new { row.ProviderId, row.Instrument, row.IntervalSeconds });
        series.HasOne<MarketSeriesProviderRow>().WithMany()
            .HasForeignKey(row => new { row.ProviderId, row.ProviderCode })
            .HasPrincipalKey(row => new { row.Id, row.Code }).OnDelete(DeleteBehavior.Restrict);
        series.Property(row => row.ProviderId).HasColumnName("provider_id");
        series.Property(row => row.ProviderCode).HasColumnName("provider_code");
        series.Property(row => row.Instrument).HasColumnName("instrument");
        series.Property(row => row.IntervalSeconds).HasColumnName("interval_seconds");
        series.Property(row => row.RequestedStart).HasColumnName("requested_start").HasColumnType("timestamp with time zone");
        series.Property(row => row.OnboardingState).HasColumnName("onboarding_state");
        series.Property(row => row.Enabled).HasColumnName("enabled");
        series.Property(row => row.SyncEnabled).HasColumnName("sync_enabled");
        series.Property(row => row.VerifyEnabled).HasColumnName("verify_enabled");
        series.Property(row => row.RepairEnabled).HasColumnName("repair_enabled");
        series.Property(row => row.StatusEnabled).HasColumnName("status_enabled");
        series.Property(row => row.OnboardingVerifiedAt).HasColumnName("onboarding_verified_at").HasColumnType("timestamp with time zone");
        series.Property(row => row.OnboardingVerifiedUntil).HasColumnName("onboarding_verified_until").HasColumnType("timestamp with time zone");
        series.Property(row => row.OnboardingMissingIntervals).HasColumnName("onboarding_missing_intervals");
        series.Property(row => row.OnboardingUnresolvedAnomalyIntervals).HasColumnName("onboarding_unresolved_anomaly_intervals");
        series.Property(row => row.OnboardingNote).HasColumnName("onboarding_note").HasMaxLength(1024);
        series.Property(row => row.Revision).HasColumnName("revision").IsConcurrencyToken().ValueGeneratedOnAddOrUpdate();
        series.Property(row => row.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").ValueGeneratedOnAddOrUpdate();
        series.Property(row => row.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp with time zone").ValueGeneratedOnAddOrUpdate();

        var maintenance = modelBuilder.Entity<MarketSeriesMaintenanceRow>();
        maintenance.ToTable("market_series_maintenance");
        maintenance.HasKey(row => new { row.ProviderId, row.Instrument, row.IntervalSeconds, row.Operation });
        maintenance.HasOne<MarketSeriesRow>().WithMany()
            .HasForeignKey(row => new { row.ProviderId, row.Instrument, row.IntervalSeconds }).OnDelete(DeleteBehavior.Restrict);
        maintenance.Property(row => row.ProviderId).HasColumnName("provider_id");
        maintenance.Property(row => row.Instrument).HasColumnName("instrument");
        maintenance.Property(row => row.IntervalSeconds).HasColumnName("interval_seconds");
        maintenance.Property(row => row.Operation).HasColumnName("operation");
        maintenance.Property(row => row.AttemptId).HasColumnName("attempt_id").IsConcurrencyToken();
        maintenance.Property(row => row.StartedAt).HasColumnName("started_at").HasColumnType("timestamp with time zone");
        maintenance.Property(row => row.FinishedAt).HasColumnName("finished_at").HasColumnType("timestamp with time zone");
        maintenance.Property(row => row.Outcome).HasColumnName("outcome");
        maintenance.Property(row => row.ChildExitCode).HasColumnName("child_exit_code");
        maintenance.Property(row => row.LastSuccessfulAt).HasColumnName("last_successful_at").HasColumnType("timestamp with time zone");
        maintenance.Property(row => row.ScopeStart).HasColumnName("scope_start").HasColumnType("timestamp with time zone");
        maintenance.Property(row => row.ScopeEnd).HasColumnName("scope_end").HasColumnType("timestamp with time zone");
        maintenance.Property(row => row.ErrorCode).HasColumnName("error_code").HasMaxLength(128);
        maintenance.Property(row => row.ResultSummary).HasColumnName("result_summary").HasColumnType("jsonb");
    }
}
