using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Text;

namespace Planner.WebApi.IntegrationTests.TestSupport;

internal sealed record Registered(string Email, string Password, Guid UserId, string AccessToken);

internal static class ApiHelpers
{
    public const string DefaultPassword = "correct horse battery";

    public static string NewEmail() => $"user-{Guid.NewGuid():N}@example.com";

    public static async Task<Registered> RegisterAsync(this HttpClient client, string? email = null, string password = DefaultPassword, string displayName = "Ann")
    {
        email ??= NewEmail();
        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new { email, password, displayName }, TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(System.Net.HttpStatusCode.Created, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        using var json = await response.ReadJsonAsync();
        return new Registered(
            email,
            password,
            json.RootElement.GetProperty("user").GetProperty("id").GetGuid(),
            json.RootElement.GetProperty("accessToken").GetString()!);
    }

    /// <summary>Signs a user who already exists in the database of the application in again, with a fresh access token.</summary>
    public static async Task<Registered> LoginAsync(this HttpClient client, Registered user)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = user.Password }, TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(System.Net.HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        using var json = await response.ReadJsonAsync();
        return user with { AccessToken = json.RootElement.GetProperty("accessToken").GetString()! };
    }

    public static async Task<JsonDocument> ReadJsonAsync(this HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

    public static Task<HttpResponseMessage> GetAsync(this HttpClient client, string url, string? bearerToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (bearerToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        }

        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>The raw <c>Set-Cookie</c> header that sets or clears the refresh cookie, or null.</summary>
    public static string? RefreshSetCookie(this HttpResponseMessage response)
        => response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.FirstOrDefault(v => v.StartsWith("planner_rt=", StringComparison.Ordinal))
            : null;

    /// <summary>The value of the refresh cookie set by the response ("" when it is being cleared), or null.</summary>
    public static string? RefreshCookieValue(this HttpResponseMessage response)
    {
        var header = response.RefreshSetCookie();
        return header?["planner_rt=".Length..].Split(';')[0];
    }

    /// <summary>An access token signed like the application's own, with the given lifetime.</summary>
    public static string ForgeToken(
        Guid userId,
        string key = PlannerApiFactory.SigningKey,
        string audience = PlannerApiFactory.Audience,
        TimeSpan? expiresIn = null)
    {
        var now = DateTime.UtcNow;
        var lifetime = expiresIn ?? TimeSpan.FromMinutes(15);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = PlannerApiFactory.Issuer,
            Audience = audience,
            Subject = new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("sub", userId.ToString())]),
            NotBefore = lifetime < TimeSpan.Zero ? now + lifetime - TimeSpan.FromHours(1) : now,
            Expires = now + lifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256),
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }
}
