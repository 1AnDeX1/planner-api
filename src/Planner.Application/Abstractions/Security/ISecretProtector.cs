namespace Planner.Application.Abstractions.Security;

/// <summary>Encrypts tracker secrets before they are stored. Secrets are never logged or returned.</summary>
public interface ISecretProtector
{
    string Protect(string plainText);

    string Unprotect(string protectedText);
}
