using NetArchTest.Rules;
using Planner.Architecture.Tests.Support;

namespace Planner.Architecture.Tests;

/// <summary>ASP.NET Identity is an infrastructure detail: the domain knows users only by <c>Guid UserId</c> (plan 02).</summary>
public class IdentityPlacementTests
{
    private const string UserType = "ApplicationUser";

    [Fact]
    public void ApplicationUser_ExistsOnlyInInfrastructureIdentity()
    {
        var misplaced = Assemblies.All
            .SelectMany(assembly => assembly.GetTypes().Select(type => (assembly, type)))
            .Where(pair => pair.type.Name == UserType)
            .Where(pair => pair.assembly != Assemblies.Infrastructure
                           || pair.type.Namespace != "Planner.Infrastructure.Identity")
            .Select(pair => pair.type.FullName)
            .ToArray();

        misplaced.ShouldBeEmpty();
        Assemblies.Infrastructure.GetTypes().ShouldContain(type => type.Name == UserType && type.Namespace == "Planner.Infrastructure.Identity");
    }

    [Fact]
    public void Domain_ContainsNoIdentityTypesAndDoesNotUseThem()
    {
        var result = Types.InAssembly(Assemblies.Domain)
            .ShouldNot()
            .HaveDependencyOnAny("Microsoft.AspNetCore.Identity", "Microsoft.Extensions.Identity", UserType)
            .GetResult();

        result.ShouldPass();
        Assemblies.Domain.GetTypes().ShouldNotContain(type => type.Name.Contains("Identity", StringComparison.Ordinal) && type.Namespace!.StartsWith("Microsoft", StringComparison.Ordinal));
    }

    [Fact]
    public void ApplicationAndControllers_DoNotUseApplicationUserOrIdentityPackages()
    {
        var application = Types.InAssembly(Assemblies.Application)
            .ShouldNot()
            .HaveDependencyOnAny("Microsoft.AspNetCore.Identity", "Microsoft.Extensions.Identity", "Planner.Infrastructure.Identity")
            .GetResult();
        var controllers = Types.InAssembly(Assemblies.WebApi)
            .That()
            .ResideInNamespaceStartingWith("Planner.WebApi.Controllers")
            .ShouldNot()
            .HaveDependencyOnAny("Microsoft.AspNetCore.Identity", "Planner.Infrastructure")
            .GetResult();

        application.ShouldPass();
        controllers.ShouldPass();
    }

    [Fact]
    public void NoGlobalRoleTypesExist()
    {
        // Roles are per project (ProjectRole); there is no global role, role entity or role claim anywhere.
        var roleTypes = Assemblies.All
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.Name is "ApplicationRole" or "IdentityRole" or "GlobalRole" or "UserRole")
            .Select(type => type.FullName)
            .ToArray();

        roleTypes.ShouldBeEmpty();
    }
}
