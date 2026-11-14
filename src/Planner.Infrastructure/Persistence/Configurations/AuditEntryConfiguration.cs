using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Planner.Domain.Auditing;
using Planner.Infrastructure.Persistence.Json;

namespace Planner.Infrastructure.Persistence.Configurations;

/// <summary>
/// docs/DATABASE.md, 4.17. user_id and project_id have no foreign keys: the log outlives users and projects.
/// The migration adds a trigger that rejects UPDATE and DELETE.
/// </summary>
public sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("audit_log");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).UseIdentityAlwaysColumn();

        builder.Property(e => e.At).IsRequired();
        builder.Property(e => e.UserId);
        builder.Property(e => e.ProjectId);
        builder.Property(e => e.Action).IsRequired();
        builder.Property(e => e.TargetType).IsRequired();
        builder.Property(e => e.TargetId);
        builder.Property(e => e.Details).HasJsonColumn();
        builder.Property(e => e.CorrelationId);

        builder.HasIndex(e => e.At).HasDatabaseName("ix_audit_log_at").IsDescending();
        builder.HasIndex(e => new { e.UserId, e.At }).HasDatabaseName("ix_audit_log_user_id_at").IsDescending(false, true);
        builder.HasIndex(e => new { e.ProjectId, e.At }).HasDatabaseName("ix_audit_log_project_id_at").IsDescending(false, true);
        builder.HasIndex(e => new { e.TargetType, e.TargetId }).HasDatabaseName("ix_audit_log_target");
    }
}
