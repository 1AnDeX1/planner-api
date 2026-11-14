using Microsoft.AspNetCore.Identity;

namespace Planner.Infrastructure.Identity;

/// <summary>
/// A user of the system. Lives in Infrastructure only: the domain refers to users by <c>Guid UserId</c>.
/// There are no global roles; roles belong to a project membership.
/// </summary>
public sealed class ApplicationUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastLoginAt { get; set; }
}
