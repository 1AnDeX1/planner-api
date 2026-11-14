using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.RateLimiting;
using Planner.Architecture.Tests.Support;

namespace Planner.Architecture.Tests;

/// <summary>The rules that plan 11 adds to the architecture: where the limits are decided, and the last look at the package list.</summary>
public partial class HardeningArchitectureTests
{
    private const BindingFlags AllMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static IEnumerable<Type> WebApiTypes() => Assemblies.WebApi.GetTypes().Where(type => !type.Name.StartsWith('<'));

    [Fact]
    public void RateLimitPolicies_AreAssignedByControllersAndNowhereElse()
    {
        var offenders = new List<string>();

        foreach (var type in WebApiTypes())
        {
            var isController = type.Namespace == "Planner.WebApi.Controllers";
            var onType = type.GetCustomAttributes<EnableRateLimitingAttribute>(inherit: false).Any();
            var onMember = type.GetMembers(AllMembers).Any(member => member.GetCustomAttributes<EnableRateLimitingAttribute>(inherit: false).Any());

            if ((onType || onMember) && !isController)
            {
                offenders.Add(type.FullName!);
            }
        }

        offenders.ShouldBeEmpty("[EnableRateLimiting] belongs to the controllers (plan 11, 11.1)");
    }

    [Fact]
    public void EveryControllerActionOfTheRateLimitedPolicies_ExistsInTheControllers()
    {
        // The policies are decided by names; a typo in one would silently leave an endpoint on the global limit only.
        var policies = typeof(Planner.WebApi.Extensions.RateLimiting.RateLimitPolicies)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToHashSet(StringComparer.Ordinal);

        var used = Assemblies.WebApi.GetTypes()
            .SelectMany(type => type.GetCustomAttributes<EnableRateLimitingAttribute>(inherit: false)
                .Concat(type.GetMethods(AllMembers).SelectMany(method => method.GetCustomAttributes<EnableRateLimitingAttribute>(inherit: false))))
            .Select(attribute => attribute.PolicyName!)
            .ToHashSet(StringComparer.Ordinal);

        used.ShouldNotBeEmpty();
        used.ShouldAllBe(name => policies.Contains(name), "every policy named on a controller is registered");
    }

    [Fact]
    public void ThePackageList_HasNoForbiddenPackage_AndNoStatisticalOrMachineLearningLibrary()
    {
        var props = File.ReadAllText(Path.Combine(Repository.Root, "Directory.Packages.props"));
        var packages = PackageVersionPattern().Matches(props).Select(match => match.Groups[1].Value).ToArray();
        string[] forbidden =
        [
            "MediatR", "AutoMapper", "FluentAssertions",
            "MathNet", "Accord", "ML.NET", "Microsoft.ML", "TorchSharp", "TensorFlow", "Tensorflow", "ScottPlot", "Statistics", "Deedle",
        ];

        packages.ShouldNotBeEmpty();
        packages.Where(name => forbidden.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))).ShouldBeEmpty();
    }

    [Fact]
    public void Hangfire_IsReferencedOnlyByInfrastructure_AndTheDomainHasNoPackageAtAll()
    {
        foreach (var project in Repository.SourceProjects())
        {
            var name = Path.GetFileNameWithoutExtension(project);
            var packages = Repository.PackageReferences(project);

            if (name == "Planner.Domain")
            {
                packages.ShouldBeEmpty("the domain has no PackageReference");
            }

            if (name != "Planner.Infrastructure")
            {
                packages.Where(package => package.StartsWith("Hangfire", StringComparison.OrdinalIgnoreCase)).ShouldBeEmpty($"{name} must not use Hangfire");
            }
        }
    }

    [Fact]
    public void TheProfileOfAccuracy_TakesItsUserFromTheCurrentUserOnly()
    {
        // The user of a personal profile is the one in the token: the read port names it `currentUserId` in every method that reads personal
        // numbers, and neither the use case nor the endpoint has any parameter that could name somebody else (ADR 0011 and 0012).
        var port = Assemblies.Application.GetType("Planner.Application.Abstractions.Persistence.IAccuracyQueries");
        port.ShouldNotBeNull();
        foreach (var method in port.GetMethods().Where(method => method.Name.StartsWith("GetOwn", StringComparison.Ordinal) || method.Name == "HasTrackerLinkAsync"))
        {
            method.GetParameters().ShouldContain(parameter => parameter.Name == "currentUserId", $"{method.Name} must take the user as currentUserId");
        }

        string[] namesOfSomebodyElse = ["userId", "personId", "accountId", "externalAccountId", "primaryPersonId"];
        var query = Assemblies.Application.GetTypes().Single(type => type.Name == "GetMyAccuracyQuery");
        query.GetProperties().Select(property => property.Name).Intersect(namesOfSomebodyElse, StringComparer.OrdinalIgnoreCase).ShouldBeEmpty();

        var controller = Assemblies.WebApi.GetTypes().Single(type => type.Name == "MeAccuracyController");
        controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(method => method.GetParameters())
            .Select(parameter => parameter.Name!)
            .Intersect(namesOfSomebodyElse, StringComparer.OrdinalIgnoreCase)
            .ShouldBeEmpty("GET /me/accuracy has no parameter that names a user");
    }

    [GeneratedRegex("PackageVersion Include=\"([^\"]+)\"")]
    private static partial Regex PackageVersionPattern();
}
