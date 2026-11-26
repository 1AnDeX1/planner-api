using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Domain.Integrations;

namespace Planner.Application.Features.Connections;

/// <summary>
/// Credentials as the user sends them (write-only: no response ever carries them).
/// <c>ToString()</c> hides the values so that logging a command cannot leak them.
/// </summary>
public sealed record CredentialsInput(string? Email, string? Token)
{
    public override string ToString() => $"{nameof(CredentialsInput)} {{ Email = ***, Token = *** }}";
}

public sealed class CredentialsInputValidator : AbstractValidator<CredentialsInput>
{
    public const int MaxEmailLength = 254;
    public const int MaxTokenLength = 2048;

    public CredentialsInputValidator()
    {
        RuleFor(x => x.Email)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .MaximumLength(MaxEmailLength).WithErrorCode("too_long");

        RuleFor(x => x.Token)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .MaximumLength(MaxTokenLength).WithErrorCode("too_long");
    }
}

/// <summary>
/// <c>TrackerCredentials</c> to and from the JSON that is encrypted into <c>tracker_connection.encrypted_credentials</c>:
/// <c>{"email":"...","token":"..."}</c>, and <c>{}</c> for a tracker without credentials.
/// </summary>
public static class ConnectionCredentialsCodec
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static TrackerCredentials FromInput(AuthMode authMode, CredentialsInput? input)
        => authMode == AuthMode.ApiToken
            ? new ApiTokenCredentials(input?.Email?.Trim() ?? string.Empty, input?.Token?.Trim() ?? string.Empty)
            : new NoCredentials();

    public static string Serialize(TrackerCredentials credentials) => credentials switch
    {
        ApiTokenCredentials token => JsonSerializer.Serialize(new ApiTokenPayload(token.Email, token.Token), Options),
        NoCredentials => "{}",
        _ => throw new NotSupportedException($"Unsupported credentials type {credentials.GetType().Name}."),
    };

    public static TrackerCredentials Deserialize(AuthMode authMode, string json)
    {
        if (authMode != AuthMode.ApiToken)
        {
            return new NoCredentials();
        }

        var payload = JsonSerializer.Deserialize<ApiTokenPayload>(json, Options)
                      ?? throw new InvalidOperationException("The stored credentials are not a valid payload.");
        return new ApiTokenCredentials(payload.Email, payload.Token);
    }

    private sealed record ApiTokenPayload(string Email, string Token);
}

/// <summary>Builds the decrypted <see cref="ConnectionInfo"/> for one call of an adapter.</summary>
public interface IConnectionInfoFactory
{
    /// <summary>
    /// The decrypted connection, or <c>409 connection.credentials_unreadable</c> when the stored credentials cannot be decrypted (the Data
    /// Protection keys that encrypted them are gone: a volume lost, a restore without the key ring). The way out is to send the credentials again.
    /// </summary>
    Result<ConnectionInfo> Create(TrackerConnection connection);

    /// <summary>Same connection, other credentials (checking new credentials before they replace the old ones).</summary>
    ConnectionInfo Create(TrackerConnection connection, TrackerCredentials credentials);
}

public sealed class ConnectionInfoFactory : IConnectionInfoFactory
{
    public const string CredentialsUnreadableCode = "connection.credentials_unreadable";

    private readonly ISecretProtector _protector;

    public ConnectionInfoFactory(ISecretProtector protector)
    {
        _protector = protector;
    }

    public Result<ConnectionInfo> Create(TrackerConnection connection)
    {
        string json;
        try
        {
            json = _protector.Unprotect(connection.EncryptedCredentials);
        }
        catch (CryptographicException)
        {
            // Nothing about the cause goes further (it names no key, no value): the answer is a code and the hint is in the documentation.
            return Error.Conflict(CredentialsUnreadableCode);
        }

        return Create(connection, ConnectionCredentialsCodec.Deserialize(connection.AuthMode, json));
    }

    public ConnectionInfo Create(TrackerConnection connection, TrackerCredentials credentials)
        => new(connection.Type, connection.BaseUrl, connection.ExternalTenantId, credentials);
}
