using Planner.Domain.Integrations;

namespace Planner.Application.Features.Connections;

/// <summary>
/// A connection as the API shows it (contract C11): never any secret, only whether credentials are stored
/// (<see cref="HasCredentials"/> is false for a tracker that needs none). <see cref="AllowIssueCreation"/> is the owner's setting;
/// <see cref="CanCreateIssues"/> says whether the tracker of the connection can create issues at all (plan 15).
/// </summary>
public sealed record ConnectionDto(
    Guid Id,
    TrackerType TrackerType,
    string DisplayName,
    string BaseUrl,
    AuthMode AuthMode,
    ConnectionStatus Status,
    bool HasCredentials,
    DateTimeOffset? LastCheckedAt,
    DateTimeOffset CreatedAt,
    bool AllowIssueCreation,
    bool CanCreateIssues)
{
    public static ConnectionDto From(TrackerConnection connection, bool canCreateIssues) => new(
        connection.Id,
        connection.Type,
        connection.DisplayName,
        connection.BaseUrl,
        connection.AuthMode,
        connection.Status,
        connection.AuthMode != AuthMode.None,
        connection.LastCheckedAt,
        connection.CreatedAt,
        connection.AllowIssueCreation,
        canCreateIssues);
}
