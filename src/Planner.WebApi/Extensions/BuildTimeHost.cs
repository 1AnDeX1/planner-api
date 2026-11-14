using System.Reflection;

namespace Planner.WebApi.Extensions;

/// <summary>
/// The OpenAPI document is generated at build time by Microsoft.Extensions.ApiDescription.Server, which runs this very
/// <c>Program</c> (Production environment, no secrets, no database) and starts the host. Startup checks that need real
/// configuration - JWT key validation, migrations - are skipped in that process; every real start still performs them.
/// </summary>
internal static class BuildTimeHost
{
    private const string DocumentGeneratorAssembly = "GetDocument.Insider";

    public static bool IsGeneratingOpenApiDocument { get; }
        = Assembly.GetEntryAssembly()?.GetName().Name == DocumentGeneratorAssembly;
}
