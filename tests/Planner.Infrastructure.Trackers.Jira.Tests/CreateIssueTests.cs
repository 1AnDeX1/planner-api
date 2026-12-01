using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Infrastructure.Trackers.Jira.Http;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;
using Planner.Infrastructure.Trackers.Jira.TestSupport;
using Planner.Infrastructure.Trackers.Jira.Text;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>Plan 15: how the Jira adapter creates an issue. What is sent, how a refusal is told, and that nothing is ever sent twice.</summary>
[Trait("UC", "UC-10")]
public class CreateIssueTests
{
    private const string TypesPath = "/rest/api/3/issue/createmeta/DEMO/issuetypes";
    private const string ComponentsPath = "/rest/api/3/project/DEMO/components";
    private const string IssuePath = "/rest/api/3/issue";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CreateIssueRequest Request(
        string type = "task",
        string? description = "First line\nsecond line\n\n\nAnother paragraph",
        IReadOnlyList<string>? components = null,
        IReadOnlyList<string>? labels = null,
        int? estimate = null)
        => new("DEMO", "Secret summary of the issue", description, type, components ?? [], labels ?? [], estimate);

    private static StubJira Stub()
        => new StubJira()
            .OnJson("GET", TypesPath, 200, new JsonObject
            {
                ["startAt"] = 0,
                ["maxResults"] = 50,
                ["total"] = 3,
                ["issueTypes"] = new JsonArray(Type("1", "Task"), Type("2", "Bug"), Type("3", "Sub-task", subtask: true)),
            })
            .OnJson("GET", ComponentsPath, 200, new JsonArray(Component("10", "Backend"), Component("11", "Web Client")));

    private static JsonObject Type(string id, string name, bool subtask = false) => new JsonObject { ["id"] = id, ["name"] = name, ["subtask"] = subtask };

    private static JsonObject Component(string id, string name) => new JsonObject { ["id"] = id, ["name"] = name };

    private static WireMock.ResponseMessage Created() => JiraDatasetServer.Json(201, new JsonObject { ["id"] = "10100", ["key"] = "DEMO-901", ["self"] = "x" });

    private static WireMock.ResponseMessage Refused(JsonObject errors, params string[] general)
        => JiraDatasetServer.Json(400, new JsonObject
        {
            ["errorMessages"] = new JsonArray([.. general.Select(message => (JsonNode)JsonValue.Create(message)!)]),
            ["errors"] = errors,
        });

    // A real time limit of the tests that run into one: far more than a request to the stub takes on a busy machine.
    private const int RealLimitSeconds = 8;

    private static (Harness Harness, ITrackerIssueCreator Creator) Create(Action<JiraOptions>? configure = null, bool fakeTime = false)
    {
        var harness = Harness.Create(configure, fakeTime);
        return (harness, harness.Creator);
    }

    private static JsonObject Fields(RecordedRequest request) => JsonNode.Parse(request.Body!)!["fields"]!.AsObject();

    private static IReadOnlyList<RecordedRequest> Posts(StubJira stub) => [.. stub.Requests.Where(request => request.Method == "POST")];

    private static IReadOnlyList<string> TrackerMessages(Error error) => [.. (IEnumerable<string>)error.Extensions!["trackerMessages"]!];

    [Fact]
    public async Task Create_SendsExactlyTheFieldsAsked_DescriptionInAdf_AndGivesTheKeyAndTheBrowseAddress()
    {
        using var stub = Stub().On("POST", IssuePath, _ => Created());
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(
            Harness.Connection(stub.Url), Request(components: ["backend", "nowhere"], labels: ["tech debt", "api"], estimate: 90), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.Key.ShouldBe("DEMO-901");
        result.Value.Url.ShouldBe(new Uri($"{stub.Url.TrimEnd('/')}/browse/DEMO-901"));
        result.Value.SkippedComponents.ShouldBe(["nowhere"]);
        result.Value.SanitizedLabels.ShouldBe(["tech_debt"]);
        result.Value.EstimateSkipped.ShouldBeFalse();

        var expected = JsonNode.Parse(
            """
            {
              "project": { "key": "DEMO" },
              "issuetype": { "id": "1" },
              "summary": "Secret summary of the issue",
              "description": {
                "version": 1,
                "type": "doc",
                "content": [
                  { "type": "paragraph", "content": [ { "type": "text", "text": "First line" }, { "type": "hardBreak" }, { "type": "text", "text": "second line" } ] },
                  { "type": "paragraph", "content": [ { "type": "text", "text": "Another paragraph" } ] }
                ]
              },
              "components": [ { "id": "10" } ],
              "labels": [ "tech_debt", "api" ],
              "timetracking": { "originalEstimate": "1h 30m" }
            }
            """);
        var sent = Fields(Posts(stub).ShouldHaveSingleItem());
        JsonNode.DeepEquals(sent, expected).ShouldBeTrue(sent.ToJsonString());
    }

    [Fact]
    public async Task Create_WithNothingOptional_LeavesTheFieldsOut_AndAsksForNoComponents()
    {
        using var stub = Stub().On("POST", IssuePath, _ => Created());
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(description: null), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        Fields(Posts(stub).ShouldHaveSingleItem()).Select(pair => pair.Key).Order().ShouldBe(["issuetype", "project", "summary"]);
        stub.Count("GET", ComponentsPath).ShouldBe(0);
    }

    [Fact]
    public async Task Create_ASubtaskType_IsNotOffered()
    {
        using var stub = Stub();
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(type: "sub-task"), Ct);

        result.Error!.Code.ShouldBe(TrackerErrors.IssueTypeNotFoundCode);
        ((IEnumerable<string>)result.Error.Extensions!["availableIssueTypes"]!).ShouldBe(["Task", "Bug"]);
        Posts(stub).ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_NoIssueTypeAtAll_MeansTheAccountMayNotCreate()
    {
        using var stub = new StubJira().OnJson("GET", TypesPath, 200, new JsonObject { ["total"] = 0, ["issueTypes"] = new JsonArray() });
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(), Ct);

        result.Error!.Code.ShouldBe(TrackerErrors.PermissionDeniedCode);
        Posts(stub).ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_ARequiredFieldIsMissing_TellsWhatJiraSaid_CleanedAndWithoutSecrets()
    {
        var secretHeader = Convert.ToBase64String("planner@example.com:tok-secret-0123456789"u8.ToArray());
        var errors = new JsonObject
        {
            ["customfield_10050"] = "Team is required.",
            ["reporter"] = $"planner@example.com may not report; token tok-secret-0123456789, header {secretHeader}\r\n  other@corp.example",
        };
        using var stub = Stub().On("POST", IssuePath, _ => Refused(errors, "Something\tgeneral.", new string('x', 400)));
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(estimate: 60), Ct);

        result.Error!.Code.ShouldBe(TrackerErrors.ValidationFailedCode);
        result.Error.Type.ShouldBe(ErrorType.Validation);
        var messages = TrackerMessages(result.Error);
        messages.ShouldBe(
        [
            "Something general.",
            new string('x', 300),
            "customfield_10050: Team is required.",
            "reporter: *** may not report; token ***, header *** ***",
        ]);
        Posts(stub).Count.ShouldBe(1, "the estimate was not what Jira refused");
        harness.Logs.Records.ShouldNotContain(record => record.Contains("Team is required", StringComparison.Ordinal)
                                                        || record.Contains("general", StringComparison.Ordinal)
                                                        || record.Contains("Secret summary", StringComparison.Ordinal)
                                                        || record.Contains("First line", StringComparison.Ordinal)
                                                        || record.Contains("tok-secret", StringComparison.Ordinal)
                                                        || record.Contains(secretHeader, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Create_ARefusalWithManyMessages_CarriesTenAtMost()
    {
        var errors = new JsonObject();
        foreach (var number in Enumerable.Range(10, 15))
        {
            errors[$"field{number}"] = "Required.";
        }

        using var stub = Stub().On("POST", IssuePath, _ => Refused(errors));
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(), Ct);

        TrackerMessages(result.Error!).Count.ShouldBe(10);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(422)]
    public async Task Create_ARefusalThatCannotBeRead_IsStillARefusal(int status)
    {
        using var stub = Stub().OnText("POST", IssuePath, status, "<html>no</html>");
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(), Ct);

        result.Error!.Code.ShouldBe(TrackerErrors.ValidationFailedCode);
        TrackerMessages(result.Error).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("timetracking")]
    [InlineData("timeoriginalestimate")]
    [InlineData("timetracking.originalEstimate")]
    public async Task Create_TheEstimateIsRefused_TheIssueIsSentOnceMoreWithoutIt(string field)
    {
        var refusal = new JsonObject { [field] = "Field cannot be set. It is not on the appropriate screen, or unknown." };
        using var stub = Stub().OnSequence("POST", IssuePath, () => Refused((JsonObject)refusal.DeepClone()), Created);
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(estimate: 45), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.EstimateSkipped.ShouldBeTrue();
        var posts = Posts(stub);
        posts.Count.ShouldBe(2);
        Fields(posts[0])["timetracking"]!["originalEstimate"]!.GetValue<string>().ShouldBe("45m");
        Fields(posts[1]).ContainsKey("timetracking").ShouldBeFalse();
        Fields(posts[1])["summary"]!.GetValue<string>().ShouldBe("Secret summary of the issue");
    }

    [Fact]
    public async Task Create_StillRefusedWithoutTheEstimate_GivesTheSecondRefusal_AfterTwoRequests()
    {
        using var stub = Stub().OnSequence(
            "POST",
            IssuePath,
            () => Refused(new JsonObject { ["timetracking"] = "no", ["duedate"] = "Due date is required." }),
            () => Refused(new JsonObject { ["duedate"] = "Due date is required." }));
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(estimate: 45), Ct);

        TrackerMessages(result.Error!).ShouldBe(["duedate: Due date is required."]);
        Posts(stub).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Create_ATimeTrackingRefusalWithoutAnEstimate_IsNotRepeated()
    {
        using var stub = Stub().On("POST", IssuePath, _ => Refused(new JsonObject { ["timetracking"] = "no" }));
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(), Ct);

        result.Error!.Code.ShouldBe(TrackerErrors.ValidationFailedCode);
        Posts(stub).Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(401, "tracker.credentials_rejected")]
    [InlineData(403, "tracker.permission_denied")]
    [InlineData(404, "tracker.not_found")]
    [InlineData(408, "tracker.unavailable")]
    [InlineData(429, "tracker.rate_limited")]
    [InlineData(500, "tracker.unavailable")]
    [InlineData(502, "tracker.unavailable")]
    [InlineData(503, "tracker.unavailable")]
    [InlineData(504, "tracker.unavailable")]
    public async Task Create_AFailureOfTheRequestThatCreates_IsNeverRepeated(int status, string code)
    {
        // The reading requests are repeated after 429 and 502-504 (ResilienceTests); the one that creates must not be: Jira may have done it.
        using var stub = Stub().On("POST", IssuePath, _ => JiraDatasetServer.Json(status, new JsonObject(), ("Retry-After", "0")));
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(estimate: 30), Ct);

        result.Error!.Code.ShouldBe(code);
        Posts(stub).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Create_NoAnswerInTime_IsUnavailable_AfterOneRequest()
    {
        // The answer does not come while the request is under way, however long the machine takes: only the limit can end it.
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stub = Stub().OnAsync("POST", IssuePath, async _ =>
        {
            await answer.Task;
            return Created();
        });
        var (harness, creator) = Create(options => options.RequestTimeoutSeconds = RealLimitSeconds);
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(), Ct);

        result.Error!.Code.ShouldBe(TrackerErrors.UnavailableCode);
        Posts(stub).Count.ShouldBe(1);
        answer.SetResult();
    }

    [Fact]
    public async Task Create_TheCallerGoesAwayAfterTheRequestLeft_ItStillFinishes()
    {
        using var caller = new CancellationTokenSource();
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stub = Stub().OnAsync("POST", IssuePath, async _ =>
        {
            arrived.SetResult();
            await answer.Task;
            return Created();
        });
        var (harness, creator) = Create();
        using var _ = harness;

        var creating = creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(), caller.Token);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        await caller.CancelAsync();
        answer.SetResult();
        var result = await creating;

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.Key.ShouldBe("DEMO-901");
    }

    [Fact]
    public async Task Create_CancelledWhileTheTypesAreRead_SendsNothingThatCreates()
    {
        using var caller = new CancellationTokenSource();
        using var stub = Stub().On("GET", ComponentsPath, _ =>
        {
            caller.Cancel();
            return JiraDatasetServer.Json(200, new JsonArray(Component("10", "Backend")));
        });
        var (harness, creator) = Create();
        using var _ = harness;

        await Should.ThrowAsync<OperationCanceledException>(
            () => creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(components: ["backend"]), caller.Token));

        Posts(stub).ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_ARedirect_IsNotFollowed_SoNothingLeavesForAnotherAddress()
    {
        using var elsewhere = new StubJira().On("POST", IssuePath, _ => Created());
        using var stub = Stub().On("POST", IssuePath, _ => JiraDatasetServer.Json(307, new JsonObject(), ("Location", elsewhere.Url + IssuePath)));
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(), Ct);

        result.Error!.Code.ShouldBe(TrackerErrors.BadResponseCode);
        Posts(stub).Count.ShouldBe(1);
        elsewhere.Requests.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{ \"id\": \"1\" }")]
    [InlineData("<html>signed in?</html>")]
    public async Task Create_AnAcceptanceWithoutAKey_IsABadResponse_AndIsNotSentAgain(string body)
    {
        using var stub = Stub().OnText("POST", IssuePath, 201, body, "application/json");
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(), Ct);

        result.Error!.Code.ShouldBe(TrackerErrors.BadResponseCode);
        Posts(stub).Count.ShouldBe(1);
    }

    // ---- The reading steps before the request that creates ---------------------------------------------------------------

    [Theory]
    [InlineData(TypesPath, 500, "{}")]
    [InlineData(TypesPath, 503, "{}")]
    [InlineData(TypesPath, 307, "{}")]
    [InlineData(TypesPath, 200, "<html>signed in?</html>")]
    [InlineData(TypesPath, 200, "{ \"total\": 1 }")]
    [InlineData(ComponentsPath, 500, "{}")]
    [InlineData(ComponentsPath, 503, "{}")]
    [InlineData(ComponentsPath, 200, "<html>signed in?</html>")]
    public async Task Create_AReadingStepFails_NothingWasCreated_SoItIsNotSent(string path, int status, string body)
    {
        using var stub = Stub().On("POST", IssuePath, _ => Created());
        if (status == 503)
        {
            stub.OnJson("GET", path, status, new JsonObject(), ("Retry-After", "0"));
        }
        else
        {
            stub.OnText("GET", path, status, body, "application/json");
        }

        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(components: ["backend"], estimate: 30), Ct);

        result.Error!.Code.ShouldBe("tracker.request_not_sent");
        result.Error.Type.ShouldBe(ErrorType.ExternalService);
        stub.Count("GET", path).ShouldBeGreaterThan(0);
        Posts(stub).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(TypesPath, 401, "tracker.credentials_rejected")]
    [InlineData(TypesPath, 403, "tracker.permission_denied")]
    [InlineData(TypesPath, 404, "tracker.not_found")]
    [InlineData(TypesPath, 429, "tracker.rate_limited")]
    [InlineData(ComponentsPath, 401, "tracker.credentials_rejected")]
    [InlineData(ComponentsPath, 403, "tracker.permission_denied")]
    [InlineData(ComponentsPath, 404, "tracker.not_found")]
    [InlineData(ComponentsPath, 429, "tracker.rate_limited")]
    public async Task Create_AReadingStepSaysWhatIsWrong_TheCodeStays(string path, int status, string code)
    {
        using var stub = Stub().On("POST", IssuePath, _ => Created());
        stub.OnJson("GET", path, status, new JsonObject(), ("Retry-After", "0"));
        var (harness, creator) = Create();
        using var _ = harness;

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(components: ["backend"]), Ct);

        result.Error!.Code.ShouldBe(code);
        Posts(stub).ShouldBeEmpty();
    }

    // ---- The slot of the request that creates ----------------------------------------------------------------------------

    private const int OneSlot = 1;

    // Makes the first creation find the only slot of the host taken when it comes to send: while the last reading request still holds
    // the slot, another holder queues for it and gets it when that request gives it back. The task is that holder's slot.
    private static Task<Task<IDisposable>> TakeTheSlotAfterTheReads(StubJira stub, Harness harness)
    {
        var gate = harness.Service<ConcurrencyGate>();
        var taken = new TaskCompletionSource<Task<IDisposable>>(TaskCreationOptions.RunContinuationsAsynchronously);
        stub.On("GET", ComponentsPath, _ =>
        {
            if (!taken.Task.IsCompleted)
            {
                taken.SetResult(gate.EnterAsync(new Uri(stub.Url), CancellationToken.None));
            }

            return JiraDatasetServer.Json(200, new JsonArray(Component("10", "Backend")));
        });
        return taken.Task;
    }

    [Fact]
    public async Task Create_NoFreeSlotWithinTheLimit_IsNotSent_AndMayBeAskedAgain()
    {
        using var stub = Stub().On("POST", IssuePath, _ => Created());
        var (harness, creator) = Create(options =>
        {
            options.MaxConcurrentRequests = OneSlot;
            // The wait for the slot runs out of this; the reading requests and the second creation stay far within it on a busy machine.
            options.RequestTimeoutSeconds = RealLimitSeconds;
        });
        using var _ = harness;
        var other = TakeTheSlotAfterTheReads(stub, harness);

        var result = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(components: ["backend"]), Ct)
            .WaitAsync(TimeSpan.FromSeconds(60), Ct);

        result.Error!.Code.ShouldBe("tracker.request_not_sent");
        result.Error.Type.ShouldBe(ErrorType.ExternalService);
        Posts(stub).ShouldBeEmpty();
        harness.Logs.Records.ShouldContain(record => record.Contains("was not sent", StringComparison.Ordinal));

        (await await other).Dispose();
        var again = await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(components: ["backend"]), Ct);

        again.IsSuccess.ShouldBeTrue(again.Error?.Code);
        Posts(stub).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Create_TheTimeLimitStartsWhenTheRequestIsSent_NotWhileItWaitsForItsSlot()
    {
        // The request waits for its slot longer than the whole limit (10 s against 8 s) and is then answered in 2 s: it succeeds only if the
        // limit counts from the sending. The limit of the request is the one of HttpClient and runs on real time. The wait for the slot has a
        // limit of the same length, which runs on the clock of the adapter: here that is a clock nobody moves, so the wait cannot run out.
        var waiting = TimeSpan.FromSeconds(RealLimitSeconds + 2);
        using var stub = Stub().OnAsync("POST", IssuePath, async _ =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None);
            return Created();
        });
        var (harness, creator) = Create(
            options =>
            {
                options.MaxConcurrentRequests = OneSlot;
                options.RequestTimeoutSeconds = RealLimitSeconds;
            },
            fakeTime: true);
        using var _ = harness;
        var other = TakeTheSlotAfterTheReads(stub, harness);

        var creating = creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(components: ["backend"]), Ct);
        var slot = await await other.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        await Task.Delay(waiting, Ct);
        creating.IsCompleted.ShouldBeFalse("the request is still waiting for its slot");
        Posts(stub).ShouldBeEmpty();
        slot.Dispose();
        var result = await creating;

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        Posts(stub).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Create_TheCallerGoesAwayWhileTheRequestWaitsForItsSlot_NothingIsSent()
    {
        using var caller = new CancellationTokenSource();
        using var stub = Stub().On("POST", IssuePath, _ => Created());
        var (harness, creator) = Create(options => options.MaxConcurrentRequests = OneSlot);
        using var _ = harness;
        var other = TakeTheSlotAfterTheReads(stub, harness);

        var creating = creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(components: ["backend"]), caller.Token);
        var slot = await await other.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        // Long enough, on a busy machine too, for the creator to have read the answer of the components and to be waiting.
        await Task.Delay(TimeSpan.FromSeconds(5), Ct);
        creating.IsCompleted.ShouldBeFalse("the request is still waiting for its slot");
        await caller.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => creating.WaitAsync(TimeSpan.FromSeconds(60), Ct));
        Posts(stub).ShouldBeEmpty();
        slot.Dispose();
    }

    // ---- Cookies ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(JiraHttpClient.ClientName)]
    [InlineData(JiraHttpClient.WriteClientName)]
    public void TheHandlers_SharedByTheConnectionsOfDifferentOwners_KeepNoCookies(string client)
    {
        using var harness = Harness.Create();

        var handler = harness.Service<IHttpMessageHandlerFactory>().CreateHandler(client);
        while (handler is DelegatingHandler { InnerHandler: { } inner })
        {
            handler = inner;
        }

        var primary = handler.ShouldBeOfType<SocketsHttpHandler>();
        primary.UseCookies.ShouldBeFalse();
        primary.AllowAutoRedirect.ShouldBe(client == JiraHttpClient.ClientName, "only the request that writes follows no redirect");
    }

    [Fact]
    public async Task ACookieOfOneAnswer_GoesWithNoLaterRequest()
    {
        using var stub = Stub();
        stub.OnJson("GET", ComponentsPath, 200, new JsonArray(Component("10", "Backend")), ("Set-Cookie", "session=of-one-owner; Path=/"))
            .On("POST", IssuePath, _ => JiraDatasetServer.Json(201, new JsonObject { ["key"] = "DEMO-901" }, ("Set-Cookie", "written=1; Path=/")));
        var (harness, creator) = Create();
        using var _ = harness;

        for (var i = 0; i < 2; i++)
        {
            (await creator.CreateIssueAsync(Harness.Connection(stub.Url), Request(components: ["backend"]), Ct)).IsSuccess.ShouldBeTrue();
        }

        stub.Requests.Count.ShouldBe(6);
        stub.Requests.ShouldAllBe(request => request.Header("Cookie") == null);
    }

    [Theory]
    [InlineData(1, "1m")]
    [InlineData(45, "45m")]
    [InlineData(60, "1h")]
    [InlineData(90, "1h 30m")]
    [InlineData(1440, "24h")]
    [InlineData(600_000, "10000h")]
    public void Duration_UsesHoursAndMinutesOnly(int minutes, string expected)
        => JiraIssueCreator.Duration(minutes).ShouldBe(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n\t\r\n ")]
    public void Adf_OfNoText_IsNoDocument(string? text)
        => PlainTextToAdf.Convert(text).ShouldBeNull();

    [Fact]
    public void Adf_NeverHasAnEmptyTextNode_AndReadsBackAsTheSameWords()
    {
        const string text = "  Title \r\n\r\n\r\n- one\u0007\r- two\n   \nlast *not markup* <b>";

        var document = PlainTextToAdf.Convert(text).ShouldNotBeNull();

        document.Content.Count.ShouldBe(3);
        document.Content.SelectMany(paragraph => paragraph.Content!).Where(node => node.Type == "text").ShouldAllBe(node => node.Text!.Length > 0);
        var json = JsonSerializer.SerializeToElement(document, JsonSerializerOptions.Web);
        AdfToPlainText.Convert(json).ShouldBe("Title\n- one\n- two\nlast *not markup* <b>");
    }
}
