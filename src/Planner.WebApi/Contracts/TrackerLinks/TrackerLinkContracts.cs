namespace Planner.WebApi.Contracts.TrackerLinks;

/// <summary>Body of <c>PUT /me/tracker-links/{projectId}</c>: the account of the tracker (as <c>searchTrackerPersons</c> returned it) that is you.</summary>
public sealed record PutTrackerLinkRequest(string? ExternalAccountId);
