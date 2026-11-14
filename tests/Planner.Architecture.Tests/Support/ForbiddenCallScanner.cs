using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Planner.Architecture.Tests.Support;

/// <summary>
/// Scans the IL of an assembly for calls that make code non-deterministic: the wall clock, unseeded randomness
/// and random GUIDs. Domain code must use <c>TimeProvider</c>, a seeded <c>Random</c> and <c>Ids.New()</c> instead.
/// </summary>
internal static class ForbiddenCallScanner
{
    private static readonly (string Type, string Method)[] Forbidden =
    [
        ("System.DateTime", "get_Now"),
        ("System.DateTime", "get_UtcNow"),
        ("System.DateTime", "get_Today"),
        ("System.DateTimeOffset", "get_Now"),
        ("System.DateTimeOffset", "get_UtcNow"),
        ("System.Guid", "NewGuid"),
        ("System.Random", "get_Shared"),
    ];

    public static IReadOnlyList<string> Find(Assembly assembly)
    {
        using var definition = AssemblyDefinition.ReadAssembly(assembly.Location);
        var found = new List<string>();

        foreach (var type in definition.MainModule.GetTypes())
        {
            foreach (var method in type.Methods.Where(m => m.HasBody))
            {
                foreach (var instruction in method.Body.Instructions)
                {
                    if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt or Code.Newobj)
                        || instruction.Operand is not MethodReference callee)
                    {
                        continue;
                    }

                    if (IsForbidden(callee))
                    {
                        found.Add($"{type.FullName}.{method.Name} calls {callee.DeclaringType.FullName}.{callee.Name}");
                    }
                }
            }
        }

        return found;
    }

    private static bool IsForbidden(MethodReference callee)
    {
        var declaringType = callee.DeclaringType.FullName;

        // new Random() without a seed.
        if (declaringType == "System.Random" && callee.Name == ".ctor" && callee.Parameters.Count == 0)
        {
            return true;
        }

        return Forbidden.Any(f => f.Type == declaringType && f.Method == callee.Name);
    }
}
