using Microsoft.AspNetCore.DataProtection;
using Planner.Application.Abstractions.Security;

namespace Planner.Infrastructure.Security;

/// <summary>
/// Encrypts tracker secrets with ASP.NET Data Protection under its own purpose, so that no other component
/// (cookies, antiforgery) can decrypt them and vice versa. Keys are kept in <c>DataProtection:KeysPath</c>.
/// </summary>
public sealed class DataProtectionSecretProtector : ISecretProtector
{
    public const string Purpose = "Planner.TrackerCredentials";

    public DataProtectionSecretProtector(IDataProtectionProvider provider)
    {
        _protector = provider.CreateProtector(Purpose);
    }

    private readonly IDataProtector _protector;

    public string Protect(string plainText)
    {
        ArgumentNullException.ThrowIfNull(plainText);
        return _protector.Protect(plainText);
    }

    public string Unprotect(string protectedText)
    {
        ArgumentNullException.ThrowIfNull(protectedText);
        return _protector.Unprotect(protectedText);
    }
}
