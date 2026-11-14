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

    // The numbers are those of the reference scenario ok_typical (tests/fixtures/simple), cut down to two analogs.
    private const string ForecastOkJson =
        """
        { "id": "0192a3f6-5b72-7f03-9eb7-4c5d6e7f8a90", "projectId": "0192a3f1-0c2d-7e5b-8a3f-6a7b8c9d0e12",
          "revision": 1, "createdAt": "2026-11-05T09:30:00Z", "updatedAt": "2026-11-05T09:30:00Z",
          "input": { "title": "Export reports to Excel for large projects", "description": "Reports of big projects time out.", "issueType": "story",
                     "components": ["export"], "labels": ["excel"], "complexity": 5, "userEstimateMinutes": 300 },
          "status": "ok",
          "p15Minutes": 306, "p50Minutes": 351, "p85Minutes": 413,
          "source": "simple", "confidence": "high", "z": null,
          "risk": { "exceedProbability": 0.9999999999999999, "level": "high" },
          "effectiveAnalogCount": 9.970960420075132,
          "calibration": { "applied": false, "qHat": null, "sampleSize": null },
          "breakdown": null,
          "model": { "engine": "simple", "version": "simple-1.0" },
          "asOf": "2026-11-05T09:30:00Z", "nominalCoverage": 0.7,
          "analogs": [
            { "issueId": "0192a3f7-6c83-7014-8fc8-5d6e7f8a9b01", "key": "DEMO-123", "title": "Export report to CSV fails for large files",
              "url": "https://demo.fake.local/browse/DEMO-123", "issueType": "story",
              "rank": 1, "distance": 0.07407407407407406, "similarity": 0.9259259259259259, "weight": 0.11008020128951093,
              "activeMinutes": 396, "originalEstimateMinutes": 316, "completedAt": "2026-03-06T12:00:00Z",
              "excluded": false, "exclusionReason": null, "exclusionNote": null, "addedManually": false, "hint": "normal",
              "whySimilar": [ { "code": "sameType", "value": null }, { "code": "sharedComponent", "value": "export" },
                              { "code": "sharedLabel", "value": "excel" }, { "code": "similarComplexity", "value": "4" },
                              { "code": "sharedTerms", "value": "export,files,large,report" } ],
              "contribution": { "type": 0.0, "labels": 0.0, "components": 0.0, "complexity": 0.018518518518518517, "text": 0.055555555555555546 } },
            { "issueId": "0192a3f7-6c84-7125-9ad9-6e7f8a9b0c12", "key": "DEMO-98", "title": "Export of the sales report is slow",
              "url": "https://demo.fake.local/browse/DEMO-98", "issueType": "story",
              "rank": 2, "distance": 0.07407407407407406, "similarity": 0.9259259259259259, "weight": 0.11008020128951093,
              "activeMinutes": 324, "originalEstimateMinutes": 259, "completedAt": "2026-02-22T12:00:00Z",
              "excluded": false, "exclusionReason": null, "exclusionNote": null, "addedManually": false, "hint": "normal",
              "whySimilar": [ { "code": "sameType", "value": null }, { "code": "sharedComponent", "value": "export" },
                              { "code": "sharedLabel", "value": "excel" }, { "code": "similarComplexity", "value": "6" } ],
              "contribution": { "type": 0.0, "labels": 0.0, "components": 0.0, "complexity": 0.018518518518518517, "text": 0.055555555555555546 } } ],
          "abstain": null, "previous": null, "linkedExternalKey": null }
        """;

    private const string ForecastAbstainedJson =
        """
        { "id": "0192a3f6-5b72-7f03-9eb7-4c5d6e7f8a91", "projectId": "0192a3f1-0c2d-7e5b-8a3f-6a7b8c9d0e13",
          "revision": 1, "createdAt": "2026-11-05T09:31:00Z", "updatedAt": "2026-11-05T09:31:00Z",
          "input": { "title": "Export reports to Excel for large projects", "description": null, "issueType": "story",
                     "components": ["export"], "labels": ["excel"], "complexity": 5, "userEstimateMinutes": 300 },
          "status": "abstained",
          "p15Minutes": null, "p50Minutes": null, "p85Minutes": null,
          "source": null, "confidence": null, "z": null, "risk": null,
          "effectiveAnalogCount": 0,
          "calibration": { "applied": false, "qHat": null, "sampleSize": null },
          "breakdown": null,
          "model": { "engine": "simple", "version": "simple-1.0" },
          "asOf": "2026-11-05T09:31:00Z", "nominalCoverage": 0.7,
          "analogs": [],
          "abstain": { "reason": "tooFewIssues", "usableIssueCount": 12, "requiredIssueCount": 20,
                       "nearest": [ { "issueId": "0192a3f7-6c85-7236-8bea-7f8a9b0c1d23", "key": "SMALL-4", "title": "Export the list to CSV",
                                      "url": "https://demo.fake.local/browse/SMALL-4", "rank": 1, "similarity": 0.8333333333333334,
                                      "activeMinutes": 360, "completedAt": "2026-03-01T12:00:00Z" } ] },
          "previous": null, "linkedExternalKey": null }
        """;

    // A second revision: one analog excluded, one made to count more, the estimate lowered; "previous" holds what it replaced.
    private const string ForecastRecalculatedJson =
        """
        { "id": "0192a3f6-5b72-7f03-9eb7-4c5d6e7f8a90", "projectId": "0192a3f1-0c2d-7e5b-8a3f-6a7b8c9d0e12",
          "revision": 2, "createdAt": "2026-11-05T09:30:00Z", "updatedAt": "2026-11-05T09:34:00Z",
          "input": { "title": "Export reports to Excel for large projects", "description": "Reports of big projects time out.", "issueType": "story",
                     "components": ["export"], "labels": ["excel"], "complexity": 5, "userEstimateMinutes": 240 },
          "status": "ok",
          "p15Minutes": 306, "p50Minutes": 342, "p85Minutes": 397,
          "source": "simple", "confidence": "high", "z": null,
          "risk": { "exceedProbability": 1.0, "level": "high" },
          "effectiveAnalogCount": 9.969366855584054,
          "calibration": { "applied": false, "qHat": null, "sampleSize": null },
          "breakdown": null,
          "model": { "engine": "simple", "version": "simple-1.0" },
          "asOf": "2026-11-05T09:30:00Z", "nominalCoverage": 0.7,
          "analogs": [
            { "issueId": "0192a3f7-6c83-7014-8fc8-5d6e7f8a9b01", "key": "DEMO-123", "title": "Export report to CSV fails for large files",
              "url": "https://demo.fake.local/browse/DEMO-123", "issueType": "story",
              "rank": 1, "distance": 0.07407407407407406, "similarity": 0.9259259259259259, "weight": 0.0,
              "activeMinutes": 396, "originalEstimateMinutes": 316, "completedAt": "2026-03-06T12:00:00Z",
              "excluded": true, "exclusionReason": "otherTechnology", "exclusionNote": "one-off migration", "addedManually": false, "hint": "normal",
              "whySimilar": [ { "code": "sameType", "value": null }, { "code": "sharedComponent", "value": "export" } ],
              "contribution": { "type": 0.0, "labels": 0.0, "components": 0.0, "complexity": 0.018518518518518517, "text": 0.055555555555555546 } },
            { "issueId": "0192a3f7-6c84-7125-9ad9-6e7f8a9b0c12", "key": "DEMO-98", "title": "Export of the sales report is slow",
              "url": "https://demo.fake.local/browse/DEMO-98", "issueType": "story",
              "rank": 2, "distance": 0.07407407407407406, "similarity": 0.9259259259259259, "weight": 0.2,
              "activeMinutes": 324, "originalEstimateMinutes": 259, "completedAt": "2026-02-22T12:00:00Z",
              "excluded": false, "exclusionReason": null, "exclusionNote": null, "addedManually": false, "hint": "more",
              "whySimilar": [ { "code": "sameType", "value": null }, { "code": "sharedComponent", "value": "export" } ],
              "contribution": { "type": 0.0, "labels": 0.0, "components": 0.0, "complexity": 0.018518518518518517, "text": 0.055555555555555546 } } ],
          "abstain": null,
          "previous": { "revision": 1, "p15Minutes": 306, "p50Minutes": 351, "p85Minutes": 413, "riskLevel": "high", "exceedProbability": 0.9999999999999999, "source": "simple" },
          "linkedExternalKey": null }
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
              "engine": "simple",
              "calibration": { "enabled": false },
              "registrationEnabled": true,
              "forecastParameterDefaults": {
                "tauDays": 365, "kappa": 5, "k": 10,
                "omega": { "type": 1, "labels": 1, "components": 1, "complexity": 1, "text": 2 },
                "kernelMinBandwidth": 0.05, "nEffMin": 3, "nMin": 20, "wMax": 20, "nominalCoverage": 0.7,
                "calibrationWindow": 60, "calibrationMin": 20,
                "trustHighFrom": 0.6, "trustMediumFrom": 0.3, "riskMediumFrom": 0.3, "riskHighFrom": 0.6,
                "rhoDefault": 0.2, "rhoMinGroups": 5, "rhoWindow": 150, "mcRuns": 10000, "lambda": 0.3,
                "kMinGroup": 3, "minTypeCount": 3, "ridge": 1e-9 },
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
              "createdAt": "2026-11-03T10:00:00Z" }
            """,
            "201"),
        ["createProject"] = new(
            """{ "connectionId": "0192a3f3-2e4f-7a7d-8c51-8c9d0e1f2a34", "externalProjectId": "10001" }""",
            """
            { "id": "0192a3f1-0c2d-7e5b-8a3f-6a7b8c9d0e12",
              "connectionId": "0192a3f3-2e4f-7a7d-8c51-8c9d0e1f2a34",
              "name": "Demo Shop",
              "externalKey": "DEMO",
              "trackerType": "fake",
              "workDayMinutes": 540,
              "workCalendar": { "timeZone": "Europe/Kyiv", "workDays": [1, 2, 3, 4, 5], "workHours": [ { "from": "09:00", "to": "18:00" } ], "holidays": [] },
              "mappingVersion": 1,
              "readiness": { "level": "red", "eligibleCount": 0, "nMin": 20 },
              "forecastParameters": {
                "tauDays": 365, "kappa": 5, "k": 10,
                "omega": { "type": 1, "labels": 1, "components": 1, "complexity": 1, "text": 2 },
                "kernelMinBandwidth": 0.05, "nEffMin": 3, "nMin": 20, "wMax": 20, "nominalCoverage": 0.7,
                "calibrationWindow": 60, "calibrationMin": 20,
                "trustHighFrom": 0.6, "trustMediumFrom": 0.3, "riskMediumFrom": 0.3, "riskHighFrom": 0.6,
                "rhoDefault": 0.2, "rhoMinGroups": 5, "rhoWindow": 150, "mcRuns": 10000, "lambda": 0.3,
                "kMinGroup": 3, "minTypeCount": 3, "ridge": 1e-9 },
              "complexityMapping": { "source": "auto", "builtAt": null, "rules": [] },
              "capabilities": { "supportsSprints": false, "supportsLinks": false } }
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
                              { "reason": "noInWorkTime", "count": 12 }, { "reason": "snapshotInconsistent", "count": 4 } ],
              "snapshotQuality": [ { "quality": "reliable", "count": 630 }, { "quality": "reconstructed", "count": 56 },
                                   { "quality": "unknown", "count": 10 }, { "quality": "inconsistent", "count": 4 } ],
              "completedRange": { "from": "2025-04-03T10:15:00Z", "to": "2026-09-30T16:40:00Z" },
              "complexityCoverage": 0.85,
              "unconfirmedStatuses": [ { "statusId": "0192a3f4-3f54-7fc2-9106-3b4c5d6e7f89", "name": "In Testing",
                                         "trackerCategory": "unknown", "role": "notCounted", "issueCount": 25 } ],
              "eligibleByType": [ { "value": "story", "count": 320, "lowData": false } ],
              "eligibleByComponent": [ { "value": "auth", "count": 53, "lowData": false } ],
              "readiness": { "level": "green", "eligibleCount": 640, "nMin": 20 },
              "lastSync": { "kind": "full", "status": "succeeded", "finishedAt": "2026-11-03T10:00:41Z" },
              "staleIssueCount": 0, "rawHistoryCoverage": 1.0 }
            """),
        ["getFacets"] = new(
            null,
            """
            { "issueTypes": [ { "value": "story", "count": 320 }, { "value": "bug", "count": 192 }, { "value": "task", "count": 128 } ],
              "components": [ { "value": "auth", "count": 53 }, { "value": "export", "count": 51 } ],
              "labels": [ { "value": "backend", "count": 140 }, { "value": "ui", "count": 96 } ] }
            """),
        ["createForecast"] = new(
            """
            { "title": "Export reports to Excel for large projects", "description": "Reports of big projects time out.",
              "issueType": "story", "components": ["export"], "labels": ["excel"], "complexity": 5, "userEstimateMinutes": 300 }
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
              "weightHints": [ { "issueId": "0192a3f7-6c84-7125-9ad9-6e7f8a9b0c12", "hint": "more" } ],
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
                "issueType": "story", "completedAt": "2026-03-06T12:00:00Z", "activeMinutes": 396,
                "url": "https://demo.fake.local/browse/DEMO-123" } ]
            """),
        ["getIssue"] = new(
            null,
            """
            { "id": "0192a3f7-6c83-7014-8fc8-5d6e7f8a9b01", "key": "DEMO-123", "title": "Export report to CSV fails for large files",
              "description": "The export stops after 10 000 rows.", "descriptionTruncated": false,
              "issueType": "story", "priority": "Medium", "components": ["export"], "labels": ["csv"], "complexity": 4,
              "storyPoints": 5, "originalEstimateMinutes": 316, "activeMinutes": 396, "episodes": 1, "reopened": false,
              "createdAt": "2026-02-20T09:00:00Z", "completedAt": "2026-03-06T12:00:00Z",
              "url": "https://demo.fake.local/browse/DEMO-123", "resolution": "Done",
              "timeline": [ { "statusName": "To Do", "role": "notCounted", "startAt": "2026-02-20T09:00:00Z", "endAt": "2026-02-24T10:00:00Z" },
                            { "statusName": "In Progress", "role": "inWork", "startAt": "2026-02-24T10:00:00Z", "endAt": "2026-03-06T12:00:00Z" },
                            { "statusName": "Done", "role": "notCounted", "startAt": "2026-03-06T12:00:00Z", "endAt": null } ] }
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
        ["updateComplexityMapping"] = new(
            """
            { "rules": [ { "from": 0, "to": 1, "level": 2 },
                         { "from": 2, "to": 2, "level": 4 },
                         { "from": 5, "to": 8, "level": 7 } ] }
            """,
            """
            { "source": "manual", "builtAt": "2026-11-05T09:00:00Z",
              "rules": [ { "from": 0, "to": 1, "level": 2 }, { "from": 2, "to": 2, "level": 4 }, { "from": 5, "to": 8, "level": 7 } ],
              "version": 2 }
            """),
        // Cut down to five of the 27 keys; the real answer has all of them in every map.
        ["getForecastParameters"] = new(
            null,
            """
            { "engine": "simple",
              "parameters": { "tauDays": null, "k": 5, "omega.text": 3, "trustMediumFrom": 0.3, "calibrationMin": 20 },
              "defaults": { "tauDays": 365, "k": 10, "omega.text": 2, "trustMediumFrom": 0.3, "calibrationMin": 20 },
              "activeInCurrentEngine": { "tauDays": false, "k": true, "omega.text": true, "trustMediumFrom": false, "calibrationMin": false },
              "bounds": {
                "tauDays": { "min": 7, "max": 3650, "minExclusive": false, "maxExclusive": false, "nullable": true, "mustBeLessThan": null, "mustNotExceed": null },
                "k": { "min": 3, "max": 50, "minExclusive": false, "maxExclusive": false, "nullable": false, "mustBeLessThan": null, "mustNotExceed": null },
                "omega.text": { "min": 0, "max": 10, "minExclusive": false, "maxExclusive": false, "nullable": false, "mustBeLessThan": null, "mustNotExceed": null },
                "trustMediumFrom": { "min": 0, "max": 1, "minExclusive": true, "maxExclusive": true, "nullable": false, "mustBeLessThan": "trustHighFrom", "mustNotExceed": null },
                "calibrationMin": { "min": 5, "max": 1000, "minExclusive": false, "maxExclusive": false, "nullable": false, "mustBeLessThan": null, "mustNotExceed": "calibrationWindow" } } }
            """),
        ["updateForecastParameters"] = new(
            """{ "k": 5, "omega": { "text": 3 }, "tauDays": null }""",
            """
            { "tauDays": null, "kappa": 5, "k": 5,
              "omega": { "type": 1, "labels": 1, "components": 1, "complexity": 1, "text": 3 },
              "kernelMinBandwidth": 0.05, "nEffMin": 3, "nMin": 20, "wMax": 20, "nominalCoverage": 0.7,
              "calibrationWindow": 60, "calibrationMin": 20,
              "trustHighFrom": 0.6, "trustMediumFrom": 0.3, "riskMediumFrom": 0.3, "riskHighFrom": 0.6,
              "rhoDefault": 0.2, "rhoMinGroups": 5, "rhoWindow": 150, "mcRuns": 10000, "lambda": 0.3,
              "kMinGroup": 3, "minTypeCount": 3, "ridge": 1e-9,
              "activeInCurrentEngine": [ "k", "nMin", "wMax", "omega", "riskMediumFrom", "riskHighFrom" ] }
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
        ["linkForecast"] = new(
            """{ "issueKey": "DEMO-672" }""",
            null),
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
