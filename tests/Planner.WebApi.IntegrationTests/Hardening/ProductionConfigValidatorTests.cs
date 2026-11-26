using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Planner.WebApi.Extensions.Hardening;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Hardening;

/// <summary>The checks of the Production environment (11.2), one violation at a time and all together.</summary>
public sealed class ProductionConfigValidatorTests : IDisposable
{
    private readonly string _keys = Path.Combine(Path.GetTempPath(), "planner-validator-keys-" + Guid.NewGuid().ToString("N"));

    public ProductionConfigValidatorTests() => Directory.CreateDirectory(_keys);

    public void Dispose()
    {
        Directory.Delete(_keys, recursive: true);
        GC.SuppressFinalize(this);
    }

    private Dictionary<string, string?> Valid() => new()
    {
        ["Auth:Jwt:SigningKey"] = "a-real-secret-that-is-long-enough-0123456789",
        ["Auth:SecureCookies"] = "true",
        ["Seed:Demo"] = "false",
        ["Cors:AllowedOrigins:0"] = "https://planner.example",
        ["ConnectionStrings:Postgres"] = "Host=db;Database=planner;Username=planner;Password=a-real-password",
        ["DataProtection:KeysPath"] = _keys,
    };

    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static HostingEnvironmentStub Environment(string name) => new HostingEnvironmentStub(name);

    [Fact]
    public void ACorrectConfiguration_HasNoProblems()
        => ProductionConfigValidator.Problems(Config(Valid())).ShouldBeEmpty();

    [Fact]
    public void ADevelopmentConfigurationIsNotCheckedOutsideProduction()
    {
        var unsafeSettings = Valid();
        unsafeSettings["Auth:SecureCookies"] = "false";

        Should.NotThrow(() => ProductionConfigValidator.EnsureValid(Config(unsafeSettings), Environment("Development"), NullLogger.Instance));
    }

    public static TheoryData<string, string?, string> Violations => new()
    {
        { "Auth:Jwt:SigningKey", "too-short", "Auth:Jwt:SigningKey must be at least 32 bytes" },
        { "Auth:Jwt:SigningKey", null, "Auth:Jwt:SigningKey must be at least 32 bytes" },
        { "Auth:Jwt:SigningKey", ProductionConfigValidator.DevelopmentSigningKey, "Auth:Jwt:SigningKey is the development key" },
        { "Auth:Jwt:SigningKey", "CHANGE_ME_jwt_signing_key_at_least_32_bytes_long", "Auth:Jwt:SigningKey is still the placeholder" },
        { "Auth:SecureCookies", "false", "Auth:SecureCookies must be true" },
        { "Seed:Demo", "true", "Seed:Demo must be false" },
        { "Cors:AllowedOrigins:0", null, "Cors:AllowedOrigins must list the origin" },
        { "Cors:AllowedOrigins:0", "*", "Cors:AllowedOrigins must not contain '*'" },
        { "ConnectionStrings:Postgres", null, "ConnectionStrings:Postgres is not set" },
        { "ConnectionStrings:Postgres", "Host=db;Database=planner;Username=planner", "ConnectionStrings:Postgres has no password" },
        { "ConnectionStrings:Postgres", "Host=db;Database=planner;Username=planner;Password=planner_dev_password", "ConnectionStrings:Postgres uses a default password" },
        { "ConnectionStrings:Postgres", "Host=db;Database=planner;Username=planner;Password=CHANGE_ME_postgres_password", "ConnectionStrings:Postgres uses a default password" },
        { "ConnectionStrings:Postgres", "this is not a connection string", "ConnectionStrings:Postgres" },
        { "ForwardedHeaders:Enabled", "true", "ForwardedHeaders:KnownProxies must list the reverse proxies" },
    };

    [Theory]
    [MemberData(nameof(Violations))]
    public void EachViolation_IsRefusedAlone_WithItsOwnMessage(string key, string? value, string expected)
    {
        var settings = Valid();
        settings[key] = value;

        var problems = ProductionConfigValidator.Problems(Config(settings));

        problems.ShouldHaveSingleItem().ShouldStartWith(expected);
    }

    [Fact]
    public void AKeysFolderThatDoesNotExist_IsRefused()
    {
        var settings = Valid();
        settings["DataProtection:KeysPath"] = Path.Combine(_keys, "missing");

        ProductionConfigValidator.Problems(Config(settings)).ShouldHaveSingleItem().ShouldStartWith("DataProtection:KeysPath does not exist");
    }

    [Fact]
    public void ForwardedHeadersWithProxies_AreAccepted_ButOnlyIfTheyAreAddresses()
    {
        var settings = Valid();
        settings["ForwardedHeaders:Enabled"] = "true";
        settings["ForwardedHeaders:KnownProxies:0"] = "10.0.0.1";
        ProductionConfigValidator.Problems(Config(settings)).ShouldBeEmpty();

        settings["ForwardedHeaders:KnownProxies:1"] = "not-an-address";
        ProductionConfigValidator.Problems(Config(settings)).ShouldHaveSingleItem().ShouldStartWith("ForwardedHeaders:KnownProxies must contain IP addresses");
    }

    [Fact]
    public void SeveralViolations_AreAllReportedInOneMessage()
    {
        var settings = Valid();
        settings["Auth:SecureCookies"] = "false";
        settings["Seed:Demo"] = "true";
        settings["Cors:AllowedOrigins:0"] = "*";
        settings["Auth:Jwt:SigningKey"] = "short";

        var thrown = Should.Throw<InvalidOperationException>(
            () => ProductionConfigValidator.EnsureValid(Config(settings), Environment("Production"), NullLogger.Instance));

        thrown.Message.ShouldContain("4 problem(s)");
        thrown.Message.ShouldContain("Auth:Jwt:SigningKey");
        thrown.Message.ShouldContain("Auth:SecureCookies");
        thrown.Message.ShouldContain("Seed:Demo");
        thrown.Message.ShouldContain("Cors:AllowedOrigins");
        thrown.Message.ShouldNotContain("short", Case.Sensitive, "a value never appears in a message, only the key");
    }

    [Fact]
    public void TheDemoTracker_IsAWarning_NotAProblem()
    {
        var settings = Valid();
        settings["Trackers:EnableFake"] = "true";
        var configuration = Config(settings);

        ProductionConfigValidator.Problems(configuration).ShouldBeEmpty();
        ProductionConfigValidator.Warnings(configuration).ShouldHaveSingleItem().ShouldContain("Trackers:EnableFake");
        Should.NotThrow(() => ProductionConfigValidator.EnsureValid(configuration, Environment("Production"), NullLogger.Instance));
    }

    [Fact]
    public void TheDevelopmentKeyOfTheValidator_IsTheOneOfAppsettingsDevelopment()
    {
        var file = Path.Combine(RepositoryPaths.Root, "src", "Planner.WebApi", "appsettings.Development.json");
        using var json = JsonDocument.Parse(File.ReadAllText(file));
        var key = json.RootElement.GetProperty("Auth").GetProperty("Jwt").GetProperty("SigningKey").GetString();
        var password = json.RootElement.GetProperty("ConnectionStrings").GetProperty("Postgres").GetString()!;

        key.ShouldBe(ProductionConfigValidator.DevelopmentSigningKey);
        password.ShouldContain("Password=" + ProductionConfigValidator.DevelopmentDatabasePassword);
    }

    private sealed class HostingEnvironmentStub : IHostEnvironment
    {
        public HostingEnvironmentStub(string name)
        {
            EnvironmentName = name;
        }

        public string EnvironmentName { get; set; }

        public string ApplicationName { get; set; } = "Planner.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
