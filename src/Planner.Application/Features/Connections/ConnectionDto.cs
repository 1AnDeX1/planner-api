using Planner.Domain.Integrations;

namespace Planner.Application.Features.Connections;

/// <summary>
/// A connection as the API shows it (contract C11): never any secret, only whether credentials are stored
/// (<see cref="HasCredentials"/> is false for a tracker that needs none).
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
    DateTimeOffset CreatedAt)
{
    public static ConnectionDto From(TrackerConnection connection) => new(
        connection.Id,
        connection.Type,
        connection.DisplayName,
        connection.BaseUrl,
        connection.AuthMode,
        connection.Status,
        connection.AuthMode != AuthMode.None,
        connection.LastCheckedAt,
        connection.CreatedAt);
}
