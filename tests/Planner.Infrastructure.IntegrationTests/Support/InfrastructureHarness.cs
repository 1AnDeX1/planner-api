using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Infrastructure.IntegrationTests.Support;

internal sealed class TestHostEnvironment : IHostEnvironment
{
    public TestHostEnvironment(string name)
    {
        EnvironmentName = name;
    }

    public string EnvironmentName { get; set; }

    public string ApplicationName { get; set; } = "Planner.Tests";

    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

/// <summary>The real Infrastructure registrations on top of a test database, a fake clock and a temporary key ring.</summary>
internal sealed class InfrastructureHarness : IAsyncDisposable, IDisposable
{
    public const string SigningKey = "test-signing-key-test-signing-key-0123456789";

    private InfrastructureHarness(ServiceProvider provider, FakeTimeProvider time, string keysPath)
    {
        Provider = provider;
        Time = time;
        KeysPath = keysPath;
    }

    public ServiceProvider Provider { get; }

    public FakeTimeProvider Time { get; }

    public string KeysPath { get; }

    public static InfrastructureHarness Create(
        string connectionString,
        string environment = "Development",
        IReadOnlyDictionary<string, string?>? overrides = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var keysPath = Path.Combine(Path.GetTempPath(), "planner-tests-keys-" + Guid.NewGuid().ToString("N"));
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = connectionString,
            ["Auth:Jwt:Issuer"] = "planner-test",
            ["Auth:Jwt:Audience"] = "planner-web",
            ["Auth:Jwt:SigningKey"] = SigningKey,
            ["Auth:Jwt:AccessTokenMinutes"] = "15",
            ["Auth:RefreshTokenDays"] = "14",
            ["Auth:RefreshReuseGraceSeconds"] = "10",
            ["DataProtection:KeysPath"] = keysPath,
        };
        foreach (var (key, value) in overrides ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var time = new FakeTimeProvider(TestData.Now);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(environment));
        services.AddSingleton<TimeProvider>(time);
        services.AddInfrastructure(configuration);
        services.AddScoped<ICurrentUser>(_ => new FakeCurrentUser());
        services.AddScoped<ICorrelationContext>(_ => new FakeCorrelation());
        configureServices?.Invoke(services);

        return new InfrastructureHarness(services.BuildServiceProvider(), time, keysPath);
    }

    public AsyncServiceScope NewScope() => Provider.CreateAsyncScope();

    public void Dispose()
    {
        Provider.Dispose();
        DeleteKeys();
    }

    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        DeleteKeys();
    }

    private void DeleteKeys()
    {
        if (Directory.Exists(KeysPath))
        {
            Directory.Delete(KeysPath, recursive: true);
        }
    }
}
