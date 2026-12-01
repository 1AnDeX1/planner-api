using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Planner.WebApi.Extensions;

/// <summary>
/// Examples of the main responses (contract C8), attached by <c>operationId</c>. They are what a frontend developer sees first,
/// so they use realistic values; none of them contains a real secret.
/// </summary>
internal static class OpenApiExamples
{
    private const string Json = "application/json";

    // A forecast from the cluster method (plan 14): the numbers are made up but consistent (nine analogs of the cluster, P15 / P50 / P85 of their times).
    private const string ForecastOkJson =
        """
        { "id": "0192a3f6-5b72-7f03-9eb7-4c5d6e7f8a90", "projectId": "0192a3f1-0c2d-7e5b-8a3f-6a7b8c9d0e12",
          "revision": 1, "createdAt": "2026-11-05T09:30:00Z", "updatedAt": "2026-11-05T09:30:00Z",
          "input": { "title": "Export reports to Excel for large projects", "description": "Reports of big projects time out.", "issueType": "story",
                     "components": ["export"], "labels": ["excel"], "userEstimateMinutes": 300 },
          "status": "ok",
          "p15Minutes": 306, "p50Minutes": 351, "p85Minutes": 413,
          "source": "cluster", "confidence": "high",
          "risk": { "exceedProbability": 0.6, "level": "high" },
          "analogCount": 17,
          "cluster": { "size": 19, "similarity": 0.71, "merged": false },
          "textMode": { "requested": "words", "used": "words", "fallbackReason": null },
          "model": { "engine": "cluster", "version": "cluster-1.0" },
          "asOf": "2026-11-05T09:30:00Z", "nominalCoverage": 0.7,
          "analogs": [
            { "issueId": "0192a3f7-6c83-7014-8fc8-5d6e7f8a9b01", "key": "DEMO-123", "title": "Export report to CSV fails for large files",
              "url": "https://demo.fake.local/browse/DEMO-123", "issueType": "story",
              "rank": 1, "similarity": 0.93,
              "targetMinutes": 396, "targetSource": "worklog", "originalEstimateMinutes": 316, "completedAt": "2026-03-06T12:00:00Z",
              "excluded": false, "exclusionReason": null, "exclusionNote": null, "addedManually": false,
              "whySimilar": { "text": 0.91, "labels": 1.0, "area": 1.0 } },
            { "issueId": "0192a3f7-6c84-7125-9ad9-6e7f8a9b0c12", "key": "DEMO-98", "title": "Export of the sales report is slow",
              "url": "https://demo.fake.local/browse/DEMO-98", "issueType": "story",
              "rank": 2, "similarity": 0.88,
              "targetMinutes": 324, "targetSource": "estimate", "originalEstimateMinutes": 259, "completedAt": "2026-02-22T12:00:00Z",
              "excluded": false, "exclusionReason": null, "exclusionNote": null, "addedManually": false,
              "whySimilar": { "text": 0.82, "labels": 1.0, "area": 1.0 } } ],
          "abstain": null, "previous": null, "linkedExternalKey": null, "linkedSource": "manual", "linkedIssue": null, "actual": null,
          "actualStatus": "notLinked", "actualUnavailableReason": null, "analogSources": { "worklog": 15, "estimate": 2 }, "confidentInTask": false,
          "userActions": { "excluded": [], "forced": [] } }
        """;

    private const string ForecastAbstainedJson =
        """
        { "id": "0192a3f6-5b72-7f03-9eb7-4c5d6e7f8a91", "projectId": "0192a3f1-0c2d-7e5b-8a3f-6a7b8c9d0e13",
          "revision": 1, "createdAt": "2026-11-05T09:31:00Z", "updatedAt": "2026-11-05T09:31:00Z",
          "input": { "title": "Export reports to Excel for large projects", "description": null, "issueType": "story",
                     "components": ["export"], "labels": ["excel"], "userEstimateMinutes": 300 },
          "status": "abstained",
          "p15Minutes": null, "p50Minutes": null, "p85Minutes": null,
          "source": null, "confidence": null, "risk": null,
          "analogCount": 3,
          "cluster": null,
          "textMode": { "requested": "words", "used": "words", "fallbackReason": null },
          "model": { "engine": "cluster", "version": "cluster-1.0" },
          "asOf": "2026-11-05T09:31:00Z", "nominalCoverage": 0.7,
          "analogs": [],
          "abstain": { "reason": "tooFewIssues", "analogCount": 3, "requiredIssueCount": 5, "nearestSources": { "worklog": 1, "estimate": 0 },
                       "nearest": [ { "issueId": "0192a3f7-6c85-7236-8bea-7f8a9b0c1d23", "key": "SMALL-4", "title": "Export the list to CSV",
                                      "url": "https://demo.fake.local/browse/SMALL-4", "rank": 1, "similarity": 0.83,
                                      "targetMinutes": 360, "targetSource": "worklog", "completedAt": "2026-03-01T12:00:00Z" } ] },
          "previous": null, "linkedExternalKey": null, "linkedSource": "manual", "linkedIssue": null, "actual": null,
          "actualStatus": "notLinked", "actualUnavailableReason": null, "analogSources": { "worklog": 0, "estimate": 0 }, "confidentInTask": false,
          "userActions": { "excluded": [], "forced": [] } }
        """;

    // A second revision: one analog excluded and the estimate lowered; "previous" holds what it replaced.
    private const string ForecastRecalculatedJson =
        """
        { "id": "0192a3f6-5b72-7f03-9eb7-4c5d6e7f8a90", "projectId": "0192a3f1-0c2d-7e5b-8a3f-6a7b8c9d0e12",
          "revision": 2, "createdAt": "2026-11-05T09:30:00Z", "updatedAt": "2026-11-05T09:34:00Z",
          "input": { "title": "Export reports to Excel for large projects", "description": "Reports of big projects time out.", "issueType": "story",
                     "components": ["export"], "labels": ["excel"], "userEstimateMinutes": 240 },
          "status": "ok",
          "p15Minutes": 300, "p50Minutes": 342, "p85Minutes": 397,
          "source": "cluster", "confidence": "high",
          "risk": { "exceedProbability": 0.8125, "level": "high" },
          "analogCount": 16,
          "cluster": { "size": 19, "similarity": 0.71, "merged": false },
          "textMode": { "requested": "words", "used": "words", "fallbackReason": null },
          "model": { "engine": "cluster", "version": "cluster-1.0" },
          "asOf": "2026-11-05T09:30:00Z", "nominalCoverage": 0.7,
          "analogs": [
            { "issueId": "0192a3f7-6c83-7014-8fc8-5d6e7f8a9b01", "key": "DEMO-123", "title": "Export report to CSV fails for large files",
              "url": "https://demo.fake.local/browse/DEMO-123", "issueType": "story",
              "rank": 1, "similarity": 0.93,
              "targetMinutes": 396, "targetSource": "worklog", "originalEstimateMinutes": 316, "completedAt": "2026-03-06T12:00:00Z",
              "excluded": true, "exclusionReason": "otherTechnology", "exclusionNote": "one-off migration", "addedManually": false,
              "whySimilar": { "text": 0.91, "labels": 1.0, "area": 1.0 } },
            { "issueId": "0192a3f7-6c84-7125-9ad9-6e7f8a9b0c12", "key": "DEMO-98", "title": "Export of the sales report is slow",
              "url": "https://demo.fake.local/browse/DEMO-98", "issueType": "story",
              "rank": 2, "similarity": 0.88,
              "targetMinutes": 324, "targetSource": "estimate", "originalEstimateMinutes": 259, "completedAt": "2026-02-22T12:00:00Z",
              "excluded": false, "exclusionReason": null, "exclusionNote": null, "addedManually": false,
              "whySimilar": { "text": 0.82, "labels": 1.0, "area": 1.0 } } ],
          "abstain": null,
          "previous": { "revision": 1, "p15Minutes": 306, "p50Minutes": 351, "p85Minutes": 413, "riskLevel": "high", "exceedProbability": 0.6, "source": "cluster" },
          "linkedExternalKey": null, "linkedSource": "manual", "linkedIssue": null, "actual": null,
          "actualStatus": "notLinked", "actualUnavailableReason": null, "analogSources": { "worklog": 14, "estimate": 2 }, "confidentInTask": false,
          "userActions": { "excluded": [ { "issueId": "0192a3f7-6c83-7014-8fc8-5d6e7f8a9b01", "reason": "otherTechnology", "note": "one-off migration" } ],
                           "forced": [] } }
        """;

    // The same forecast once an issue was created from it: linked, and waiting for the actual time.
    private static readonly string ForecastOkLinkedJson = ForecastOkJson
        .Replace("\"linkedExternalKey\": null", "\"linkedExternalKey\": \"ACME-214\"", StringComparison.Ordinal)
        .Replace("\"linkedSource\": \"manual\"", "\"linkedSource\": \"created\"", StringComparison.Ordinal)
        .Replace("\"actualStatus\": \"notLinked\"", "\"actualStatus\": \"pending\"", StringComparison.Ordinal);

    // An issue created from a forecast (plan 15), with what the tracker left out or changed.
    private static readonly string CreatedTrackerIssueJson =
        $$"""
        { "key": "ACME-214", "url": "https://acme.atlassian.net/browse/ACME-214",
          "forecast": {{ForecastOkLinkedJson}},
          "skippedComponents": ["reports"], "sanitizedLabels": ["large_files"], "estimateSkipped": false }
        """;

    private sealed record Example(
        string? Request,
        string? Response,
        string Status = "200",
        IReadOnlyDictionary<string, NamedExample>? NamedResponses = null);

    /// <summary>One of several examples of the same message, for an operation that has more than one typical answer.</summary>
    private sealed record NamedExample(string Summary, string Json);

    private static readonly Dictionary<string, Example> ByOperation = new()
    {
        ["login"] = new(
            """{ "email": "ann@example.com", "password": "correct horse battery" }""",
            """
            { "accessToken": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIwMTkyYTNmMC0uLi4ifQ.signature",
              "tokenType": "Bearer",
              "expiresAt": "2026-11-03T10:15:00Z",
              "user": { "id": "0192a3f0-7b1e-7c4a-9d2e-5f6a7b8c9d01", "displayName": "Ann" } }
            """),
        ["getMe"] = new(
            null,
            """
            { "id": "0192a3f0-7b1e-7c4a-9d2e-5f6a7b8c9d01",
              "displayName": "Ann",
              "memberships": [
                { "projectId": "0192a3f1-0c2d-7e5b-8a3f-6a7b8c9d0e12", "projectName": "Scrum project", "role": "teamLead" },
                { "projectId": "0192a3f2-1d3e-7f6c-9b40-7b8c9d0e1f23", "projectName": "Mobile app", "role": "developer" } ] }
            """),
        ["getMeta"] = new(
            null,
            """
            { "version": "0.1.0",
              "engine": "cluster",
              "calibration": { "enabled": false },
              "registrationEnabled": true,
              "forecastParameterDefaults": {
                "alphaText": 0.6, "alphaLabels": 0.2, "alphaArea": 0.2, "nMin": 5, "sMin": 0.2, "wMax": 10, "epsBorder": 0.05, "nCl": 10, "analogsShown": 10,
                "riskMediumFrom": 0.3, "riskHighFrom": 0.6, "trustHighN": 15, "trustHighRatio": 3, "trustMediumN": 8, "trustMediumRatio": 5,
                "textMode": "words", "seed": 42, "kMinGroup": 5 },
              "availableTextModes": [ "words" ],
              "trackers": [
                { "type": "jira", "available": false },
                { "type": "azureDevOps", "available": false },
                { "type": "fake", "available": true } ] }
            """),
        ["createConnection"] = new(
            """
            { "trackerType": "jira",
              "displayName": "Acme Jira",
              "baseUrl": "https://acme.atlassian.net",
              "authMode": "apiToken",
              "credentials": { "email": "ann@example.com", "token": "<API token of the account>" } }
            """,
            """
            { "id": "0192a3f3-2e4f-7a7d-8c51-8c9d0e1f2a34",
              "trackerType": "jira",
              "displayName": "Acme Jira",
              "baseUrl": "https://acme.atlassian.net",
              "authMode": "apiToken",
              "status": "active",
              "hasCredentials": true,
              "lastCheckedAt": "2026-11-03T10:00:00Z",
              "createdAt": "2026-11-03T10:00:00Z",
              "allowIssueCreation": false,
              "canCreateIssues": true }
            """,
            "201"),
        ["updateConnectionSettings"] = new(
            """{ "allowIssueCreation": true }""",
            """
            { "id": "0192a3f3-2e4f-7a7d-8c51-8c9d0e1f2a34",
              "trackerType": "jira",
              "displayName": "Acme Jira",
              "baseUrl": "https://acme.atlassian.net",
              "authMode": "apiToken",
              "status": "active",
              "hasCredentials": true,
              "lastCheckedAt": "2026-11-03T10:00:00Z",
              "createdAt": "2026-11-03T10:00:00Z",
              "allowIssueCreation": true,
              "canCreateIssues": true }
            """),
        ["createProject"] = new(
            """{ "connectionId": "0192a3f3-2e4f-7a7d-8c51-8c9d0e1f2a34", "externalProjectId": "10001" }""",
            """
            { "id": "0192a3f1-0c2d-7e5b-8a3f-6a7b8c9d0e12",
              "connectionId": "0192a3f3-2e4f-7a7d-8c51-8c9d0e1f2a34",
              "name": "Demo Shop",
              "externalKey": "DEMO",
              "trackerType": "fake",
              "workDayMinutes": 480,
              "readiness": { "level": "red", "eligibleCount": 0, "nMin": 5, "targetSources": { "worklog": 0, "estimate": 0 } },
              "forecastParameters": {
                "alphaText": 0.6, "alphaLabels": 0.2, "alphaArea": 0.2, "nMin": 5, "sMin": 0.2, "wMax": 10, "epsBorder": 0.05, "nCl": 10, "analogsShown": 10,
                "riskMediumFrom": 0.3, "riskHighFrom": 0.6, "trustHighN": 15, "trustHighRatio": 3, "trustMediumN": 8, "trustMediumRatio": 5,
                "textMode": "words", "seed": 42, "kMinGroup": 5 },
              "capabilities": { "supportsSprints": true, "supportsLinks": false, "supportsIssueCreation": false, "supportsBacklog": true } }
            """,
            "201"),
        ["startSync"] = new(
            """{ "kind": "full" }""",
            """{ "syncRunId": "0192a3f5-4a61-7ef2-8da6-3b4c5d6e7f89" }""",
            "202"),
        ["listSyncRuns"] = new(
            null,
            """
            { "items": [
                { "id": "0192a3f5-4a61-7ef2-8da6-3b4c5d6e7f89", "kind": "full", "status": "succeeded",
                  "startedAt": "2026-11-03T10:00:02Z", "finishedAt": "2026-11-03T10:00:41Z",
                  "fetchedCount": 700, "upsertedCount": 700, "eligibleCount": 640, "ineligibleCount": 60,
                  "errorCode": null, "requestedBy": "user" } ],
              "page": 1, "pageSize": 20, "totalCount": 1 }
            """),
        ["getDataQuality"] = new(
            null,
            """
            { "completedCount": 700, "eligibleCount": 640,
              "ineligible": [ { "reason": "excludedResolution", "count": 24 }, { "reason": "belowMinThreshold", "count": 20 },
                              { "reason": "noTarget", "count": 12 }, { "reason": "snapshotInconsistent", "count": 4 } ],
              "snapshotQuality": [ { "quality": "reliable", "count": 630 }, { "quality": "reconstructed", "count": 56 },
                                   { "quality": "unknown", "count": 10 }, { "quality": "inconsistent", "count": 4 } ],
              "completedRange": { "from": "2025-04-03T10:15:00Z", "to": "2026-09-30T16:40:00Z" },
              "complexityCoverage": 0.85,
              "targetSources": [ { "source": "worklog", "completedCount": 444, "completedShare": 0.634, "eligibleCount": 400 },
                                 { "source": "estimate", "completedCount": 244, "completedShare": 0.349, "eligibleCount": 240 },
                                 { "source": "none", "completedCount": 12, "completedShare": 0.017, "eligibleCount": 0 } ],
              "storyPointsOrigins": [ { "origin": "creation", "eligibleCount": 540 }, { "origin": "firstSet", "eligibleCount": 40 }, { "origin": "none", "eligibleCount": 60 } ],
              "noCompletedAt": { "count": 0, "beforeCreatedCount": 0 },
              "eligibleByType": [ { "value": "story", "count": 320, "lowData": false } ],
              "eligibleByComponent": [ { "value": "auth", "count": 53, "lowData": false } ],
              "readiness": { "level": "green", "eligibleCount": 640, "nMin": 20, "targetSources": { "worklog": 400, "estimate": 240 } },
              "lastSync": { "kind": "full", "status": "succeeded", "finishedAt": "2026-11-03T10:00:41Z" },
              "staleIssueCount": 0 }
            """),
        ["getFacets"] = new(
            null,
            """
            { "issueTypes": [ { "value": "story", "count": 320 }, { "value": "bug", "count": 192 }, { "value": "task", "count": 128 } ],
              "components": [ { "value": "auth", "count": 53 }, { "value": "export", "count": 51 } ],
              "labels": [ { "value": "backend", "count": 140 }, { "value": "ui", "count": 96 } ] }
            """),
        ["getForecastInputOptions"] = new(
            null,
            """
            { "types": [ { "name": "story", "eligibleCount": 320, "forecastable": true }, { "name": "epic", "eligibleCount": 3, "forecastable": false } ],
              "components": [ { "name": "auth", "count": 53 }, { "name": "export", "count": 51 } ],
              "labels": [ { "name": "backend", "count": 140 }, { "name": "ui", "count": 96 } ] }
            """),
        ["createForecast"] = new(
            """
            { "title": "Export reports to Excel for large projects", "description": "Reports of big projects time out.",
              "issueType": "story", "components": ["export"], "labels": ["excel"], "userEstimateMinutes": 300, "confidentInTask": false }
            """,
            null,
            "201",
            new Dictionary<string, NamedExample>
            {
                ["ok"] = new("A forecast with analogs", ForecastOkJson),
                ["abstained"] = new("Too little history: a refusal is a successful answer", ForecastAbstainedJson),
            }),
        ["recalculateForecast"] = new(
            """
            { "excluded": [ { "issueId": "0192a3f7-6c83-7014-8fc8-5d6e7f8a9b01", "reason": "otherTechnology", "note": "one-off migration" } ],
              "forced": [],
              "userEstimateMinutes": 240 }
            """,
            ForecastRecalculatedJson),
        ["getForecast"] = new(null, ForecastRecalculatedJson),
        ["listForecasts"] = new(
            null,
            """
            { "items": [
                { "id": "0192a3f6-5b72-7f03-9eb7-4c5d6e7f8a90", "title": "Export reports to Excel for large projects",
                  "createdAt": "2026-11-05T09:30:00Z", "revision": 2, "status": "ok",
                  "p15Minutes": 306, "p50Minutes": 351, "p85Minutes": 413, "confidence": "high", "riskLevel": "high",
                  "userEstimateMinutes": 240, "linkedExternalKey": null } ],
              "page": 1, "pageSize": 20, "totalCount": 1 }
            """),
        ["searchIssues"] = new(
            null,
            """
            [ { "issueId": "0192a3f7-6c83-7014-8fc8-5d6e7f8a9b01", "key": "DEMO-123", "title": "Export report to CSV fails for large files",
                "issueType": "story", "completedAt": "2026-03-06T12:00:00Z", "targetMinutes": 396, "targetSource": "worklog",
                "url": "https://demo.fake.local/browse/DEMO-123" } ]
            """),
        ["getIssue"] = new(
            null,
            """
            { "id": "0192a3f7-6c83-7014-8fc8-5d6e7f8a9b01", "key": "DEMO-123", "title": "Export report to CSV fails for large files",
              "description": "The export stops after 10 000 rows.", "descriptionTruncated": false,
              "issueType": "story", "priority": "Medium", "components": ["export"], "labels": ["csv"], "complexity": 4,
              "storyPoints": 5, "originalEstimateMinutes": 316, "timeSpentMinutes": 396, "targetMinutes": 396, "targetSource": "worklog",
              "createdAt": "2026-02-20T09:00:00Z", "completedAt": "2026-03-06T12:00:00Z",
              "url": "https://demo.fake.local/browse/DEMO-123", "resolution": "Done" }
            """),
        ["listMembers"] = new(
            null,
            """
            [ { "userId": "0192a3f0-7b1e-7c4a-9d2e-5f6a7b8c9d01", "displayName": "Ann", "email": "ann@example.com", "role": "teamLead", "addedAt": "2026-11-03T10:00:00Z" },
              { "userId": "0192a3f0-7b1e-7c4a-9d2e-5f6a7b8c9d02", "displayName": "Dan", "email": "dan@example.com", "role": "developer", "addedAt": "2026-11-04T08:15:00Z" } ]
            """),
        ["addMember"] = new(
            """{ "email": "Dan@Example.com", "role": "developer" }""",
            """{ "userId": "0192a3f0-7b1e-7c4a-9d2e-5f6a7b8c9d02", "displayName": "Dan", "email": "dan@example.com", "role": "developer", "addedAt": "2026-11-04T08:15:00Z" }""",
            "201"),
        ["changeMemberRole"] = new(
            """{ "role": "teamLead" }""",
            """{ "userId": "0192a3f0-7b1e-7c4a-9d2e-5f6a7b8c9d02", "displayName": "Dan", "email": "dan@example.com", "role": "teamLead", "addedAt": "2026-11-04T08:15:00Z" }"""),
        // Cut down to a few of the keys; the real answer has all of them in every map.
        ["getForecastParameters"] = new(
            null,
            """
            { "engine": "cluster",
              "parameters": { "alphaText": 0.6, "nMin": 8, "sMin": 0.2, "riskMediumFrom": 0.3, "seed": 42 },
              "defaults": { "alphaText": 0.6, "nMin": 5, "sMin": 0.2, "riskMediumFrom": 0.3, "seed": 42 },
              "bounds": {
                "alphaText": { "min": 0, "max": 1, "minExclusive": false, "maxExclusive": false, "mustBeLessThan": null },
                "nMin": { "min": 3, "max": 500, "minExclusive": false, "maxExclusive": false, "mustBeLessThan": null },
                "sMin": { "min": 0, "max": 1, "minExclusive": false, "maxExclusive": false, "mustBeLessThan": null },
                "riskMediumFrom": { "min": 0, "max": 1, "minExclusive": true, "maxExclusive": true, "mustBeLessThan": "riskHighFrom" },
                "seed": { "min": -9007199254740991, "max": 9007199254740991, "minExclusive": false, "maxExclusive": false, "mustBeLessThan": null } },
              "textMode": "words",
              "defaultTextMode": "words",
              "availableTextModes": [ "words" ],
              "textIndex": { "mode": "words", "extracted": 0, "eligible": 640 } }
            """),
        ["updateForecastParameters"] = new(
            """{ "nMin": 8, "alphaText": 0.5, "alphaLabels": 0.3 }""",
            """
            { "alphaText": 0.6, "alphaLabels": 0.2, "alphaArea": 0.2, "nMin": 5, "sMin": 0.2, "wMax": 10, "epsBorder": 0.05, "nCl": 10, "analogsShown": 10,
              "riskMediumFrom": 0.3, "riskHighFrom": 0.6, "trustHighN": 15, "trustHighRatio": 3, "trustMediumN": 8, "trustMediumRatio": 5,
              "textMode": "words", "seed": 42, "kMinGroup": 5 }
            """),
        ["deleteProject"] = new("""{ "confirmKey": "DEMO" }""", null, "204"),
        ["listAuditEntries"] = new(
            null,
            """
            { "items": [
                { "id": 42, "at": "2026-11-05T09:12:00Z", "action": "parameters.changed", "targetType": "project",
                  "targetId": "0192a3f1-0c2d-7e5b-8a3f-6a7b8c9d0e12",
                  "actor": { "userId": "0192a3f0-7b1e-7c4a-9d2e-5f6a7b8c9d01", "displayName": "Ann" },
                  "details": { "changes": [ { "key": "k", "from": 10, "to": 5 }, { "key": "omega.text", "from": 2, "to": 3 } ] } },
                { "id": 41, "at": "2026-11-05T09:05:00Z", "action": "member.added", "targetType": "user",
                  "targetId": "0192a3f0-7b1e-7c4a-9d2e-5f6a7b8c9d02",
                  "actor": { "userId": "0192a3f0-7b1e-7c4a-9d2e-5f6a7b8c9d01", "displayName": "Ann" },
                  "details": { "role": "developer" } },
                { "id": 40, "at": "2026-11-03T10:00:00Z", "action": "project.created", "targetType": "project",
                  "targetId": "0192a3f1-0c2d-7e5b-8a3f-6a7b8c9d0e12", "actor": null, "details": { "externalKey": "DEMO" } } ],
              "page": 1, "pageSize": 20, "totalCount": 3 }
            """),
        ["createForecastTrackerIssue"] = new(
            """{ "summary": "Export reports to Excel", "includeEstimate": true, "includeForecastRange": false }""",
            CreatedTrackerIssueJson,
            "201"),
        ["getBacklog"] = new(
            null,
            """
            { "items": [
                { "externalKey": "DEMO-719", "title": "Support export csv for large archive", "description": "The export of a large report has to stream the file.",
                  "issueType": "Story", "components": ["export"], "labels": ["export", "files"], "originalEstimateMinutes": 360,
                  "status": "To Do", "sprintName": "Demo Sprint 12", "position": 1 },
                { "externalKey": "DEMO-672", "title": "Fix login token for session", "description": "The token flow is affected, together with session.",
                  "issueType": "Bug", "components": ["auth"], "labels": ["login"], "originalEstimateMinutes": null,
                  "status": "In Progress", "sprintName": "Demo Sprint 12", "position": 2 } ],
              "offset": 0, "limit": 2, "hasMore": true }
            """),
        ["createForecastFromBacklog"] = new(
            """{ "externalKey": "DEMO-719", "confidentInTask": false }""",
            null,
            "201"),
        ["createForecastsFromBacklog"] = new(
            """{ "externalKeys": [ "DEMO-719", "DEMO-716", "DEMO-99999" ], "confidentInTask": false }""",
            """
            { "items": [
                { "externalKey": "DEMO-719", "forecastId": "0192a3f6-1a10-7d2e-9b41-2c3d4e5f6a70", "forecastStatus": "ok", "reused": false, "linked": true, "error": null },
                { "externalKey": "DEMO-716", "forecastId": "0192a3f6-1a11-7e3f-8c52-3d4e5f6a7b81", "forecastStatus": "abstained", "reused": false, "linked": false, "error": null },
                { "externalKey": "DEMO-99999", "forecastId": null, "forecastStatus": null, "reused": false, "linked": false,
                  "error": { "code": "issue.not_found_in_tracker", "errors": null } } ] }
            """),
        ["linkForecast"] = new(
            """{ "issueKey": "DEMO-672" }""",
            null),
        ["createSprintPlan"] = new(
            """
            { "name": "Sprint 12", "capacityMinutes": 960, "confidence": 0.85,
              "forecastIds": [ "0192a3f6-1a10-7d2e-9b41-2c3d4e5f6a70", "0192a3f6-1a11-7e3f-8c52-3d4e5f6a7b81" ] }
            """,
            """
            { "id": "0192a3f7-2b20-7a4f-9d63-4e5f6a7b8c92", "projectId": "0192a3f1-0c2d-7e5b-8a3f-6a7b8c9d0e12", "name": "Sprint 12",
              "capacityMinutes": 960, "confidence": 0.85, "iterations": 10000,
              "forecastIds": [ "0192a3f6-1a10-7d2e-9b41-2c3d4e5f6a70", "0192a3f6-1a11-7e3f-8c52-3d4e5f6a7b81" ],
              "isStale": false, "createdAt": "2026-11-28T09:00:00Z", "updatedAt": "2026-11-28T09:00:00Z", "computedAt": "2026-11-28T09:00:00Z",
              "result": { "p15Minutes": 540, "p50Minutes": 780, "p85Minutes": 1140, "meanMinutes": 812.4, "pFit": 0.72, "recommendedCount": 1,
                "humanEstimateSumMinutes": 720, "itemsWithHumanEstimate": 2,
                "pFitPrefix": [ { "forecastId": "0192a3f6-1a10-7d2e-9b41-2c3d4e5f6a70", "count": 1, "pFit": 1 },
                                { "forecastId": "0192a3f6-1a11-7e3f-8c52-3d4e5f6a7b81", "count": 2, "pFit": 0.72 } ],
                "items": [ { "forecastId": "0192a3f6-1a10-7d2e-9b41-2c3d4e5f6a70", "position": 1, "p15Minutes": 240, "p50Minutes": 360, "p85Minutes": 600,
                             "meanMinutes": 398.5, "varianceShare": 0.41, "sampleSize": 23, "confidence": "high", "userEstimateMinutes": 360 },
                           { "forecastId": "0192a3f6-1a11-7e3f-8c52-3d4e5f6a7b81", "position": 2, "p15Minutes": 210, "p50Minutes": 390, "p85Minutes": 660,
                             "meanMinutes": 413.9, "varianceShare": 0.59, "sampleSize": 17, "confidence": "medium", "userEstimateMinutes": 360 } ],
                "excluded": [],
                "distribution": [ { "minutes": 300, "probability": 0.01 }, { "minutes": 780, "probability": 0.5 }, { "minutes": 1800, "probability": 1 } ] } }
            """,
            "201"),
        ["previewSprintPlan"] = new(
            """{ "capacityMinutes": 960, "forecastIds": [ "0192a3f6-1a10-7d2e-9b41-2c3d4e5f6a70", "0192a3f6-1a12-7f40-9d63-4e5f6a7b8c92" ] }""",
            """
            { "capacityMinutes": 960, "confidence": 0.85, "iterations": 10000,
              "result": { "p15Minutes": 240, "p50Minutes": 360, "p85Minutes": 600, "meanMinutes": 398.5, "pFit": 1, "recommendedCount": 1,
                "humanEstimateSumMinutes": 360, "itemsWithHumanEstimate": 1,
                "pFitPrefix": [ { "forecastId": "0192a3f6-1a10-7d2e-9b41-2c3d4e5f6a70", "count": 1, "pFit": 1 } ],
                "items": [ { "forecastId": "0192a3f6-1a10-7d2e-9b41-2c3d4e5f6a70", "position": 1, "p15Minutes": 240, "p50Minutes": 360, "p85Minutes": 600,
                             "meanMinutes": 398.5, "varianceShare": 1, "sampleSize": 23, "confidence": "high", "userEstimateMinutes": 360 } ],
                "excluded": [ { "forecastId": "0192a3f6-1a12-7f40-9d63-4e5f6a7b8c92", "position": 2, "reason": "sampleUnavailable", "abstainReason": null } ],
                "distribution": [ { "minutes": 180, "probability": 0.04 }, { "minutes": 360, "probability": 0.52 }, { "minutes": 900, "probability": 1 } ] } }
            """),
        ["getTrust"] = new(
            null,
            """
            { "nominalCoverage": 0.7, "minAuthors": 3, "windowMonths": 6,
              "overall": { "forecastCount": 9, "authorCount": 4, "hidden": false, "lowData": false, "withinRangeShare": 0.6666666666666666, "medianActualToP50": 1.02 },
              "overallExcludesHiddenGroups": true,
              "hiddenGroupCount": 1,
              "months": [
                { "month": "2026-09", "forecastCount": null, "authorCount": null, "hidden": true, "lowData": false, "withinRangeShare": null, "medianActualToP50": null },
                { "month": "2026-10", "forecastCount": 9, "authorCount": 4, "hidden": false, "lowData": false, "withinRangeShare": 0.6666666666666666, "medianActualToP50": 1.02 } ] }
            """),
        ["getEstimationAnalytics"] = new(
            null,
            """
            { "groupBy": "component", "minPersons": 3, "factor": 1.5,
              "groups": [
                { "value": "export", "hidden": false, "lowData": false, "issueCount": 51, "personCount": 5, "medianActualToEstimate": 1.12, "withinFactorShare": 0.78 },
                { "value": "legacy-import", "hidden": true, "lowData": null, "issueCount": null, "personCount": null, "medianActualToEstimate": null, "withinFactorShare": null } ] }
            """),
        ["listProjectStatuses"] = new(
            null,
            """
            [ { "id": "0192a3f4-3f50-7b8e-9d62-9d0e1f2a3b45", "externalStatusId": "1", "name": "To Do", "trackerCategory": "toDo",
                "role": "notCounted", "roleSource": "auto", "suggestedRole": "notCounted", "inWorkflow": true, "position": 1 },
              { "id": "0192a3f4-3f51-7c9f-8e73-0e1f2a3b4c56", "externalStatusId": "2", "name": "In Progress", "trackerCategory": "inProgress",
                "role": "inWork", "roleSource": "auto", "suggestedRole": "inWork", "inWorkflow": true, "position": 2 },
              { "id": "0192a3f4-3f52-7da0-9f84-1f2a3b4c5d67", "externalStatusId": "3", "name": "Code Review", "trackerCategory": "inProgress",
                "role": "waiting", "roleSource": "auto", "suggestedRole": "waiting", "inWorkflow": true, "position": 3 },
              { "id": "0192a3f4-3f53-7eb1-8095-2a3b4c5d6e78", "externalStatusId": "6", "name": "Done", "trackerCategory": "done",
                "role": "notCounted", "roleSource": "auto", "suggestedRole": "notCounted", "inWorkflow": true, "position": 6 } ]
            """),
    };

    public static Task Add(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (operation.OperationId is not { } id || !ByOperation.TryGetValue(id, out var example))
        {
            return Task.CompletedTask;
        }

        if (example.Request is not null && operation.RequestBody?.Content?.TryGetValue(Json, out var request) == true)
        {
            request.Example = JsonNode.Parse(example.Request);
        }

        if (example.NamedResponses is not null
            && operation.Responses?.TryGetValue(example.Status, out var named) == true
            && named is OpenApiResponse { Content: { } namedContent }
            && namedContent.TryGetValue(Json, out var namedResponse))
        {
            namedResponse.Examples = example.NamedResponses.ToDictionary(
                pair => pair.Key,
                pair => (IOpenApiExample)new OpenApiExample { Summary = pair.Value.Summary, Value = JsonNode.Parse(pair.Value.Json) });
        }

        if (example.Response is not null
            && operation.Responses?.TryGetValue(example.Status, out var ok) == true
            && ok is OpenApiResponse { Content: { } content }
            && content.TryGetValue(Json, out var response))
        {
            response.Example = JsonNode.Parse(example.Response);
        }

        return Task.CompletedTask;
    }
}
