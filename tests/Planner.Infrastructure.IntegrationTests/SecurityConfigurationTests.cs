using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Integrations;
using Planner.Infrastructure.Trackers.Fake;
using Planner.Infrastructure.Identity;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Security;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>Tests that need no database: secret protection, JWT configuration rules and service registration.</summary>
public sealed class SecurityConfigurationTests : IDisposable
{
    private readonly string _keysPath = Path.Combine(Path.GetTempPath(), "planner-keys-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_keysPath))
        {
            Directory.Delete(_keysPath, recursive: true);
        }
    }

    private static IDataProtectionProvider ProviderFor(string path)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection().SetApplicationName("Planner").PersistKeysToFileSystem(new DirectoryInfo(path));
        return services.BuildServiceProvider().GetRequiredService<IDataProtectionProvider>();
    }

    private DataProtectionSecretProtector NewProtector()
        => new(ProviderFor(_keysPath));

    // ---- DataProtectionSecretProtector

    [Fact]
    public void Protect_RoundTrips()
    {
        var protector = NewProtector();

        protector.Unprotect(protector.Protect("""{"email":"a@b.co","token":"s3cret-token"}""")).ShouldBe("""{"email":"a@b.co","token":"s3cret-token"}""");
    }

    [Fact]
    public void Protect_CipherTextDoesNotContainThePlainText()
    {
        var cipher = NewProtector().Protect("s3cret-token-value");

        cipher.ShouldNotContain("s3cret-token-value");
        cipher.ShouldNotContain("s3cret");
    }

    [Fact]
    public void Protect_SamePlainTextGivesDifferentCipherTexts()
    {
        var protector = NewProtector();

        protector.Protect("same").ShouldNotBe(protector.Protect("same"));
    }

    [Fact]
    public void Unprotect_ASecondInstanceWithTheSameKeysPath_CanDecrypt()
    {
        var cipher = NewProtector().Protect("shared secret");

        NewProtector().Unprotect(cipher).ShouldBe("shared secret");
    }

    [Fact]
    public void Unprotect_AnotherKeyRing_CannotDecrypt()
    {
        var cipher = NewProtector().Protect("shared secret");
        var elsewhere = new DataProtectionSecretProtector(
            ProviderFor(_keysPath + "-other"));

        try
        {
            Should.Throw<CryptographicException>(() => elsewhere.Unprotect(cipher));
        }
        finally
        {
            Directory.Delete(_keysPath + "-other", recursive: true);
        }
    }

    [Fact]
    public void Unprotect_AnotherPurposeCannotDecrypt_AndIsNotDecryptableByThem()
    {
        var provider = ProviderFor(_keysPath);
        var secrets = new DataProtectionSecretProtector(provider);
        var foreign = provider.CreateProtector("Some.Other.Purpose");

        Should.Throw<CryptographicException>(() => foreign.Unprotect(secrets.Protect("secret")));
        Should.Throw<CryptographicException>(() => secrets.Unprotect(foreign.Protect("secret")));
    }

    [Fact]
    public void Unprotect_Garbage_Throws()
        => Should.Throw<CryptographicException>(() => NewProtector().Unprotect("not-a-protected-payload"));

    // ---- JwtOptionsValidator

    private static JwtOptions ValidOptions() => new()
    {
        Issuer = "planner-api",
        Audience = "planner-web",
        SigningKey = "a-perfectly-fine-signing-key-0123456789",
        AccessTokenMinutes = 15,
    };

    private static ValidateOptionsResult Validate(JwtOptions options, string environment = "Production")
        => new JwtOptionsValidator(new TestHostEnvironment(environment)).Validate(null, options);

    [Fact]
    public void JwtOptions_Valid_Passes()
        => Validate(ValidOptions()).Succeeded.ShouldBeTrue();

    [Fact]
    public void JwtOptions_ShortKey_Fails_InEveryEnvironment()
    {
        var options = ValidOptions();
        options.SigningKey = "too-short-key";

        Validate(options, "Production").Failed.ShouldBeTrue();
        Validate(options, "Development").Failed.ShouldBeTrue();
    }

    [Fact]
    public void JwtOptions_KeyOfExactlyThirtyTwoBytes_Passes_AndThirtyOneFails()
    {
        var thirtyTwo = ValidOptions();
        thirtyTwo.SigningKey = new string('k', 32);
        var thirtyOne = ValidOptions();
        thirtyOne.SigningKey = new string('k', 31);

        Validate(thirtyTwo).Succeeded.ShouldBeTrue();
        Validate(thirtyOne).Failed.ShouldBeTrue();
    }

    [Fact]
    public void JwtOptions_PlaceholderKeyFromEnvExample_FailsOutsideDevelopment()
    {
        var options = ValidOptions();
        options.SigningKey = "CHANGE_ME_jwt_signing_key_at_least_32_bytes_long";

        var production = Validate(options, "Production");

        production.Failed.ShouldBeTrue();
        production.FailureMessage.ShouldNotContain(options.SigningKey, Case.Insensitive, "the key must never be printed");
        Validate(options, "Staging").Failed.ShouldBeTrue();
        Validate(options, "Development").Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void JwtOptions_MissingIssuerAudienceOrLifetime_Fail()
    {
        var noIssuer = ValidOptions();
        noIssuer.Issuer = " ";
        var noAudience = ValidOptions();
        noAudience.Audience = string.Empty;
        var noLifetime = ValidOptions();
        noLifetime.AccessTokenMinutes = 0;

        Validate(noIssuer).Failed.ShouldBeTrue();
        Validate(noAudience).Failed.ShouldBeTrue();
        Validate(noLifetime).Failed.ShouldBeTrue();
    }

    [Fact]
    public void JwtOptions_NoKeyAtAll_Fails()
    {
        var options = ValidOptions();
        options.SigningKey = string.Empty;

        Validate(options).Failed.ShouldBeTrue();
    }

    // ---- registration

    [Fact]
    public void AddInfrastructure_RegistersTheSecretProtectorAndCreatesTheKeyDirectoryOnFirstUse()
    {
        using var harness = InfrastructureHarness.Create(
            "Host=unused;Database=unused",
            overrides: new Dictionary<string, string?> { ["DataProtection:KeysPath"] = _keysPath });
        Directory.Exists(_keysPath).ShouldBeFalse("nothing touches the file system while services are registered");

        var cipher = harness.Provider.GetRequiredService<ISecretProtector>().Protect("x");

        Directory.Exists(_keysPath).ShouldBeTrue();
        harness.Provider.GetRequiredService<ISecretProtector>().Unprotect(cipher).ShouldBe("x");
    }

    [Fact]
    public void AddInfrastructure_FakeTrackerAvailability_FollowsConfiguration()
    {
        // The composition root registers the demo adapter only when the switch is on; the catalog reports what is registered.
        using var enabled = InfrastructureHarness.Create(
            "Host=unused",
            overrides: new Dictionary<string, string?> { ["Trackers:EnableFake"] = "true" },
            configureServices: services => services.AddFakeTracker());
        using var disabled = InfrastructureHarness.Create("Host=unused");

        enabled.Provider.GetRequiredService<ITrackerCatalog>().List().Single(t => t.Type == TrackerType.Fake).Available.ShouldBeTrue();
        disabled.Provider.GetRequiredService<ITrackerCatalog>().List().Any(t => t.Type == TrackerType.Fake).ShouldBeFalse();
        disabled.Provider.GetRequiredService<ITrackerCatalog>().List().ShouldAllBe(t => !t.Available);
    }

    [Fact]
    public void AddInfrastructure_StartupValidation_RejectsAPlaceholderKeyInProduction()
    {
        using var harness = InfrastructureHarness.Create(
            "Host=unused",
            environment: "Production",
            overrides: new Dictionary<string, string?> { ["Auth:Jwt:SigningKey"] = "CHANGE_ME_jwt_signing_key_at_least_32_bytes_long" });

        Should.Throw<OptionsValidationException>(() => harness.Provider.GetRequiredService<IOptions<JwtOptions>>().Value);
    }

    [Fact]
    public void AddInfrastructure_ResolvesTheOptionsFromConfiguration()
    {
        using var harness = InfrastructureHarness.Create(
            "Host=unused",
            overrides: new Dictionary<string, string?> { ["Auth:AllowRegistration"] = "true", ["Auth:SecureCookies"] = "false", ["Forecasting:Engine"] = "simple" });

        var auth = harness.Provider.GetRequiredService<IOptions<Planner.Application.Features.Auth.AuthOptions>>().Value;

        auth.AllowRegistration.ShouldBeTrue();
        auth.SecureCookies.ShouldBeFalse();
        auth.RefreshTokenDays.ShouldBe(14);
        auth.RefreshReuseGraceSeconds.ShouldBe(10);
        harness.Provider.GetRequiredService<IOptions<JwtOptions>>().Value.AccessTokenMinutes.ShouldBe(15);
    }
}
