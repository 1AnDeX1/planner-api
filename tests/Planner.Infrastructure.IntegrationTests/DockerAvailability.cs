namespace Planner.Infrastructure.IntegrationTests;

/// <summary>
/// Detects a local Docker engine so that container-based tests skip with a clear message instead of failing.
/// Usage: <c>[Fact(Skip = DockerAvailability.SkipMessage, SkipUnless = nameof(DockerAvailability.IsAvailable), SkipType = typeof(DockerAvailability))]</c>.
/// </summary>
public static class DockerAvailability
{
    public const string SkipMessage = "Docker is not available: start Docker Desktop (or set DOCKER_HOST) to run database tests.";

    public static bool IsAvailable { get; } = Detect();

    private static bool Detect()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_HOST")))
        {
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            string[] pipes = ["dockerDesktopLinuxEngine", "docker_engine"];
            return pipes.Any(pipe => File.Exists($@"\\.\pipe\{pipe}"));
        }

        return File.Exists("/var/run/docker.sock");
    }
}
