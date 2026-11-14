using System.Reflection;
using NetArchTest.Rules;
using Planner.Architecture.Tests.Support;

namespace Planner.Architecture.Tests;

/// <summary>Plan 07: the forecast engine is a pure function of its input, and the only provider of history lives in Infrastructure.Forecasting.</summary>
public class ForecastArchitectureTests
{
    private static readonly string[] ForbiddenDependencies =
    [
        "System.Net.Http",
        "Microsoft.EntityFrameworkCore",
        "Microsoft.Extensions",
        "Microsoft.AspNetCore",
        "Hangfire",
        "Planner.Application",
        "Planner.Infrastructure",
        "Planner.WebApi",
    ];

    // Statistical and machine-learning libraries are forbidden until the real engine of a later plan (CLAUDE.md, rule 10).
    private static readonly string[] ForbiddenPackagePrefixes =
    [
        "MathNet", "Accord", "Microsoft.ML", "ML.", "TorchSharp", "TensorFlow", "NumSharp", "SciSharp", "Meta.Numerics", "AlgLib",
        "ILGPU", "Deedle", "Statistics", "Statsmodels", "CenterSpace", "MathNet.Numerics", "SharpLearning", "Catalyst", "Lucene", "Microsoft.SemanticKernel",
    ];

    [Theory]
    [InlineData("Planner.Domain.Forecasting")]
    [InlineData("Planner.Domain.Predictions")]
    public void ForecastNamespaces_DoNotDependOnEfFrameworkExtensionsOrHttp(string @namespace)
    {
        var types = Types.InAssembly(Assemblies.Domain).That().ResideInNamespaceStartingWith(@namespace);

        types.GetTypes().ShouldNotBeEmpty($"{@namespace} must contain types");
        types.ShouldNot().HaveDependencyOnAny(ForbiddenDependencies).GetResult().ShouldPass(@namespace);
    }

    [Fact]
    public void Forecasting_DoesNotUseTheWallClockRandomnessOrRandomGuids()
    {
        var calls = ForbiddenCallScanner.Find(Assemblies.Domain)
            .Where(call => call.StartsWith("Planner.Domain.Forecasting.", StringComparison.Ordinal) || call.StartsWith("Planner.Domain.Predictions.", StringComparison.Ordinal))
            .ToArray();
        calls.ShouldBeEmpty();

        // The engine uses no randomness at all, seeded or not.
        Types.InAssembly(Assemblies.Domain)
            .That().ResideInNamespaceStartingWith("Planner.Domain.Forecasting")
            .ShouldNot().HaveDependencyOn("System.Random")
            .GetResult().ShouldPass("Domain.Forecasting uses System.Random");
    }

    [Fact]
    public void Forecasting_HasNoMutableStaticFields_AndTheEngineHasNoState()
    {
        const BindingFlags all = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        var mutable = Assemblies.Domain.GetTypes()
            .Where(type => type.Namespace?.StartsWith("Planner.Domain.Forecasting", StringComparison.Ordinal) == true)
            .Where(type => !type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false))
            .SelectMany(type => type.GetFields(all).Select(field => (type, field)))
            .Where(pair => !pair.field.IsInitOnly && !pair.field.IsLiteral)
            .Select(pair => $"{pair.type.FullName}.{pair.field.Name}")
            .ToArray();
        mutable.ShouldBeEmpty();

        var engine = Assemblies.Domain.GetType("Planner.Domain.Forecasting.Engines.SimpleForecastEngine");
        engine.ShouldNotBeNull();
        engine.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(field => field.FieldType.Name)
            .ShouldAllBe(name => name == "SimpleEngineSettings", "the engine keeps its immutable settings and nothing else");
    }

    [Fact]
    public void ThePackageListOfTheSolution_HasNoStatisticalOrMachineLearningLibrary()
    {
        var packages = File.ReadAllText(Path.Combine(Repository.Root, "Directory.Packages.props"));
        var included = System.Text.RegularExpressions.Regex.Matches(packages, "PackageVersion Include=\"([^\"]+)\"")
            .Select(match => match.Groups[1].Value)
            .ToArray();

        included.ShouldNotBeEmpty();
        included.Where(name => ForbiddenPackagePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))).ShouldBeEmpty();
    }

    [Fact]
    public void HistoryProviders_LiveOnlyInInfrastructureForecasting()
    {
        var providerInterface = Assemblies.Application.GetType("Planner.Application.Abstractions.Forecasting.IHistoryProvider");
        providerInterface.ShouldNotBeNull();

        var implementations = Assemblies.All
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && providerInterface.IsAssignableFrom(type))
            .ToArray();

        implementations.ShouldNotBeEmpty();
        implementations.ShouldAllBe(type => type.Namespace == "Planner.Infrastructure.Forecasting" && type.Assembly == Assemblies.Infrastructure);
    }

    [Fact]
    public void ForecastEngines_LiveOnlyInTheDomainEngines()
    {
        var engineInterface = Assemblies.Domain.GetType("Planner.Domain.Forecasting.Engines.IForecastEngine");
        engineInterface.ShouldNotBeNull();

        var implementations = Assemblies.All
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && engineInterface.IsAssignableFrom(type))
            .ToArray();

        implementations.ShouldNotBeEmpty();
        implementations.ShouldAllBe(type => type.Namespace == "Planner.Domain.Forecasting.Engines");
    }

    [Fact]
    public void TheStableContract_IsInTheDomainAndHasTheDocumentedShape()
    {
        var run = Assemblies.Domain.GetType("Planner.Domain.Forecasting.Engines.IForecastEngine")!.GetMethod("Run")!;

        run.GetParameters().Select(p => p.ParameterType.Name).ShouldBe(["ForecastRequest", "HistorySnapshot", "ForecastParameters"]);
        run.ReturnType.Name.ShouldBe("ForecastResult");
    }
}
