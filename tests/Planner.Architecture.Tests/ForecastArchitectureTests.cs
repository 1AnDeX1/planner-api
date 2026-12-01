using System.Reflection;
using NetArchTest.Rules;
using Planner.Architecture.Tests.Support;

namespace Planner.Architecture.Tests;

/// <summary>Plan 07 and 14: the forecast engine is a pure function of its input (the only randomness is the own deterministic generator), and the only providers of history and of the model live in Infrastructure.Forecasting.</summary>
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

    // Statistical and machine-learning libraries are forbidden (CLAUDE.md, rule 10): the cluster method is written by hand.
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

        // System.Random is forbidden everywhere in the forecast and in the sprint plans (whose sum is simulated): its sequence is not specified
        // and changes between runtimes.
        foreach (var @namespace in new[] { "Planner.Domain.Forecasting", "Planner.Domain.Sprints" })
        {
            var types = Types.InAssembly(Assemblies.Domain).That().ResideInNamespaceStartingWith(@namespace);
            types.GetTypes().ShouldNotBeEmpty($"{@namespace} has no types: the rule would check nothing");
            types.ShouldNot().HaveDependencyOn("System.Random")
                .GetResult().ShouldPass($"{@namespace} uses System.Random");
        }
    }

    [Fact]
    public void TheOnlySourceOfRandomness_IsTheOwnDeterministicGenerator_TakingASeed()
    {
        var generators = Assemblies.Domain.GetTypes()
            .Where(type => type.Namespace?.StartsWith("Planner.Domain.Forecasting", StringComparison.Ordinal) == true)
            .Where(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance).Any(method => method.Name is "NextDouble" or "NextInt" or "NextUInt64"))
            .Select(type => type.Name)
            .ToArray();

        generators.ShouldBe(["DeterministicRandom"]);

        // The seed is a constructor argument: there is no way to create it from the clock or from the environment.
        var constructors = Assemblies.Domain.GetType("Planner.Domain.Forecasting.Clustering.DeterministicRandom")!.GetConstructors();
        constructors.Select(constructor => constructor.GetParameters().Select(p => p.ParameterType.Name).ToArray()).ShouldBe([["UInt64"]]);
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

        var engine = Assemblies.Domain.GetType("Planner.Domain.Forecasting.Engines.ClusterForecastEngine");
        engine.ShouldNotBeNull();
        engine.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .ShouldBeEmpty("the engine has no state at all: one instance serves every request");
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
    public void ModelProviders_LiveOnlyInInfrastructureForecasting()
    {
        var providerInterface = Assemblies.Application.GetType("Planner.Application.Abstractions.Forecasting.IForecastModelProvider");
        providerInterface.ShouldNotBeNull();

        var implementations = Assemblies.All
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && providerInterface.IsAssignableFrom(type))
            .ToArray();

        implementations.ShouldNotBeEmpty();
        implementations.ShouldAllBe(type => type.Namespace == "Planner.Infrastructure.Forecasting" && type.Assembly == Assemblies.Infrastructure);
    }

    [Fact]
    public void TheConceptExtractor_IsAPort_ImplementedOnlyInInfrastructure_AndTheDomainKnowsNothingOfIt()
    {
        var port = Assemblies.Application.GetType("Planner.Application.Abstractions.Forecasting.ITextConceptExtractor");
        port.ShouldNotBeNull();

        Assemblies.All
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && port.IsAssignableFrom(type))
            .ShouldAllBe(type => type.Assembly == Assemblies.Infrastructure, "the service is reached only from Infrastructure");

        Types.InAssembly(Assemblies.Domain).ShouldNot().HaveDependencyOnAny("System.Net.Http", "Anthropic").GetResult().ShouldPass("Domain reaches the network");
        Types.InAssembly(Assemblies.Application).ShouldNot().HaveDependencyOn("System.Net.Http").GetResult().ShouldPass("Application reaches the network");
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
    public void TheContract_IsInTheDomainAndHasTheDocumentedShape()
    {
        var run = Assemblies.Domain.GetType("Planner.Domain.Forecasting.Engines.IForecastEngine")!.GetMethod("Run")!;

        run.GetParameters().Select(p => p.ParameterType.Name).ShouldBe(["ForecastRequest", "ClusterModel", "ForecastParameters"]);
        run.ReturnType.Name.ShouldBe("ForecastResult");
    }
}
