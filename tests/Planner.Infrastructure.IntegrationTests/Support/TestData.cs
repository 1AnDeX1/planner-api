using Microsoft.EntityFrameworkCore;
using Npgsql;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Common;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;
using Planner.Infrastructure.Identity;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.IntegrationTests.Support;

internal sealed class FakeCurrentUser : ICurrentUser
{
    public FakeCurrentUser(Guid? userId = null)
    {
        UserId = userId;
    }

    public Guid? UserId { get; }

    public bool IsAuthenticated => UserId is not null;

    public Guid RequireUserId() => UserId ?? throw new InvalidOperationException("Not authenticated.");
}

internal sealed class FakeCorrelation : ICorrelationContext
{
    public FakeCorrelation(string? id = "corr-test")
    {
        CorrelationId = id;
    }

    public string? CorrelationId { get; }
}

/// <summary>Builders of valid rows. Each test works in its own database, so keys never collide.</summary>
internal static class TestData
{
    public static readonly DateTimeOffset Now = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    public static async Task<Guid> AddUserAsync(AppDbContext db, string? email = null, bool isActive = true)
    {
        email ??= $"{Guid.NewGuid():N}@example.com";
        var user = new ApplicationUser
        {
            Id = Ids.New(),
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            DisplayName = "Test user",
            IsActive = isActive,
            CreatedAt = Now,
            SecurityStamp = Guid.NewGuid().ToString("N"),
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    public static async Task<TrackerConnection> AddConnectionAsync(AppDbContext db, Guid ownerId, string baseUrl = "https://acme.atlassian.net")
    {
        var connection = TrackerConnection.Create(ownerId, TrackerType.Jira, "Acme", baseUrl, AuthMode.ApiToken, "protected", "cloud-1", Now);
        db.TrackerConnections.Add(connection);
        await db.SaveChangesAsync();
        return connection;
    }

    public static Project NewProject(Guid connectionId, Guid authorId, string key = "SCRUM", string name = "Scrum project")
        => Project.Create(connectionId, "10001", key, name, authorId, Now);

    /// <summary>A user, a connection and a saved project with that user as team lead.</summary>
    public static async Task<(Guid UserId, TrackerConnection Connection, Project Project)> AddProjectAsync(AppDbContext db, string key = "SCRUM", string name = "Scrum project")
    {
        var userId = await AddUserAsync(db);
        var connection = await AddConnectionAsync(db, userId, $"https://{key.ToLowerInvariant()}.atlassian.net");
        var project = NewProject(connection.Id, userId, key, name);
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return (userId, connection, project);
    }
}

internal static class Sql
{
    public static async Task<int> ExecuteAsync(string connectionString, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = Command(connection, sql, parameters);
        return await command.ExecuteNonQueryAsync();
    }

    public static async Task<T?> ScalarAsync<T>(string connectionString, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = Command(connection, sql, parameters);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? default : (T)value;
    }

    public static async Task<List<string>> ColumnAsync(string connectionString, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = Command(connection, sql, parameters);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    /// <summary>The SQLSTATE of the PostgreSQL error the statement raises (23505 unique, 23503 foreign key, 23514 check), or null.</summary>
    public static async Task<string?> SqlStateOfAsync(string connectionString, string sql, params (string Name, object? Value)[] parameters)
    {
        try
        {
            await ExecuteAsync(connectionString, sql, parameters);
            return null;
        }
        catch (PostgresException ex)
        {
            return ex.SqlState;
        }
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, string sql, (string Name, object? Value)[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }
}
