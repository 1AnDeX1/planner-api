using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Planner.Domain.Integrations;
using Planner.Infrastructure.Identity;
using Planner.Infrastructure.Persistence.Conversions;

namespace Planner.Infrastructure.Persistence.Configurations;

/// <summary>docs/DATABASE.md, 4.1.</summary>
public sealed class TrackerConnectionConfiguration : IEntityTypeConfiguration<TrackerConnection>
{
    public const string Table = "tracker_connection";

    public void Configure(EntityTypeBuilder<TrackerConnection> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "tracker_type"), EnumColumns.CheckSql<TrackerType>("tracker_type"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "auth_mode"), EnumColumns.CheckSql<AuthMode>("auth_mode"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "status"), EnumColumns.CheckSql<ConnectionStatus>("status"));
        });

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();

        builder.Property(c => c.OwnerUserId).IsRequired();
        builder.Property(c => c.Type).HasColumnName("tracker_type").HasSnakeCaseEnum().IsRequired();
        builder.Property(c => c.DisplayName).IsRequired();
        builder.Property(c => c.BaseUrl).IsRequired();
        builder.Property(c => c.AuthMode).HasSnakeCaseEnum().IsRequired();
        builder.Property(c => c.EncryptedCredentials).IsRequired();
        builder.Property(c => c.ExternalTenantId);
        builder.Property(c => c.Status).HasSnakeCaseEnum().IsRequired();
        builder.Property(c => c.LastCheckedAt);
        builder.Property(c => c.AllowIssueCreation).IsRequired().HasDefaultValue(false);
        builder.Property(c => c.CreatedAt).IsRequired();
        builder.Property(c => c.UpdatedAt).IsRequired();
        builder.Property(c => c.CredentialsUpdatedAt);

        builder.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(c => c.OwnerUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(c => new { c.OwnerUserId, c.Type, c.BaseUrl }).HasDatabaseName("ux_tracker_connection_owner_type_url").IsUnique();
        builder.HasIndex(c => c.OwnerUserId).HasDatabaseName("ix_tracker_connection_owner_user_id");
    }
}

/// <summary>docs/DATABASE.md, 4.2.</summary>
public sealed class TrackerPersonConfiguration : IEntityTypeConfiguration<TrackerPerson>
{
    public void Configure(EntityTypeBuilder<TrackerPerson> builder)
    {
        builder.ToTable("tracker_person");

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();

        builder.Property(p => p.ConnectionId).IsRequired();
        builder.Property(p => p.ExternalAccountId).IsRequired();
        builder.Property(p => p.IsBot).IsRequired().HasDefaultValue(false);
        builder.Property(p => p.IsActive).IsRequired().HasDefaultValue(true).HasSentinel(true);
        builder.Property(p => p.CreatedAt).IsRequired();

        builder.HasOne<TrackerConnection>().WithMany().HasForeignKey(p => p.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(p => p.LinkedUserId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(p => new { p.ConnectionId, p.ExternalAccountId }).HasDatabaseName("ux_tracker_person_connection_account").IsUnique();

        // One user is one account per connection.
        builder.HasIndex(p => new { p.ConnectionId, p.LinkedUserId })
            .HasDatabaseName("ux_tracker_person_connection_linked_user")
            .IsUnique()
            .HasFilter("linked_user_id IS NOT NULL");
        builder.HasIndex(p => p.LinkedUserId)
            .HasDatabaseName("ix_tracker_person_linked_user_id")
            .HasFilter("linked_user_id IS NOT NULL");
    }
}
