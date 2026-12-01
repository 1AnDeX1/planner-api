namespace Planner.WebApi.Extensions.RateLimiting;

/// <summary>Names of the rate-limit policies; controllers assign them with <c>[EnableRateLimiting(RateLimitPolicies.X)]</c> (and nowhere else).</summary>
public static class RateLimitPolicies
{
    public const string Auth = "auth";
    public const string Forecast = "forecast";
    public const string Sync = "sync";
    public const string Admin = "admin";
    public const string SprintPreview = "sprintPreview";
}
