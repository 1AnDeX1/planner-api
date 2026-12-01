using Planner.JiraSeed;

namespace Planner.Infrastructure.Trackers.Jira.Tests.Seed;

/// <summary>The whole tool against the in-memory stand-in: which requests it sends and what it prints.</summary>
public sealed class SeedAppTests : IDisposable
{
    private const int Count = 12;

    private readonly StubJira _jira = new();
    private readonly StringWriter _output = new();

    public void Dispose()
    {
        _jira.Dispose();
        _output.Dispose();
    }

    private Task<int> Run(params string[] args)
    {
        var variables = StubJira.Variables();
        return new SeedApp(name => variables.GetValueOrDefault(name), _output, () => new Forwarder(_jira))
            .RunAsync([.. args, "--count", Count.ToString(System.Globalization.CultureInfo.InvariantCulture)], TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData]
    [InlineData("--dry-run")]
    [InlineData("--dry-run", "--force")]
    public async Task DryRun_OnlyReads(params string[] args)
    {
        var code = await Run(args);

        code.ShouldBe(0);
        _jira.Requests.ShouldNotBeEmpty();
        _jira.Writes.ShouldBeEmpty();
        AssertNoSecrets();
    }

    [Fact]
    public async Task DryRun_WithoutVariables_SendsNothing()
    {
        var code = await new SeedApp(_ => null, _output, () => new Forwarder(_jira)).RunAsync([], TestContext.Current.CancellationToken);

        code.ShouldBe(0);
        _jira.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task SeedRest_NonEmptyProjectWithoutForce_WritesNothing()
    {
        var code = await Run("--seed-rest");

        code.ShouldBe(1);
        _jira.Writes.ShouldBeEmpty();
        _output.ToString().ShouldContain("--force");
    }

    [Fact]
    public async Task SeedRest_TimeTrackingOff_WritesNothing()
    {
        _jira.TimeTrackingEnabled = false;

        (await Run("--seed-rest", "--force")).ShouldBe(1);

        _jira.Writes.ShouldBeEmpty();
    }

    [Fact]
    public async Task SeedRest_NoRightToCreateTheMissingComponents_WritesNothing()
    {
        _jira.IsProjectAdministrator = false;

        (await Run("--seed-rest", "--force")).ShouldBe(1);

        _jira.Writes.ShouldBeEmpty();
        _output.ToString().ShouldContain("ADMINISTER_PROJECTS");
    }

    [Fact]
    public async Task SeedRest_CreatesLogsAndCompletes_AndNeverTouchesTheIssueThatWasThere()
    {
        var plan = SeedPlan.Build(Count);

        var code = await Run("--seed-rest", "--force");

        code.ShouldBe(0);
        _jira.IssueCount.ShouldBe(Count + 1);
        _jira.DoneCount.ShouldBe(Count);
        _jira.WorklogCount.ShouldBe(plan.Issues.Count(i => i.TimeSpentMinutes is not null));
        _jira.Writes.ShouldAllBe(w => w.Method == "POST" && !w.Path.Contains("/issue/PT2-1/"));
        _jira.Writes.Count(w => w.Path == "/rest/api/3/component").ShouldBe(plan.ComponentNames.Count);

        // All issues are created before the first worklog or transition.
        var writes = _jira.Writes.Select(w => w.Path).ToList();
        writes.FindLastIndex(p => p == "/rest/api/3/issue").ShouldBeLessThan(writes.FindIndex(p => p.Contains("/issue/PT2-")));
        _jira.Writes.Where(w => w.Path.Contains("/worklog")).ShouldAllBe(w => w.Path.Contains("adjustEstimate=leave"));
        _jira.Writes.ShouldContain(w => w.Body!.Contains("\"resolution\""));
        AssertNoSecrets();
    }

    [Fact]
    public async Task SeedRest_RunAgain_WritesNothingNew()
    {
        await Run("--seed-rest", "--force");
        var written = _jira.Writes.Count();

        var code = await Run("--seed-rest", "--force");

        code.ShouldBe(0);
        _jira.Writes.Count().ShouldBe(written);
        _jira.IssueCount.ShouldBe(Count + 1);
    }

    [Fact]
    public async Task SeedRest_AfterAFailure_FinishesWithoutDuplicates()
    {
        // The components (at most 12), the 12 issues and a few of the later writes get through.
        _jira.RefuseWritesAfter = 30;
        (await Run("--seed-rest", "--force")).ShouldBe(1);
        _jira.DoneCount.ShouldBeLessThan(Count);
        AssertNoSecrets();
        _jira.RefuseWritesAfter = null;

        var code = await Run("--seed-rest", "--force");

        code.ShouldBe(0);
        _jira.IssueCount.ShouldBe(Count + 1);
        _jira.DoneCount.ShouldBe(Count);
        _jira.WorklogCount.ShouldBe(SeedPlan.Build(Count).Issues.Count(i => i.TimeSpentMinutes is not null));
    }

    [Fact]
    public async Task SeedRest_MarkNotReadable_StopsAfterTheFirstIssue()
    {
        _jira.KeepsMarks = false;

        (await Run("--seed-rest", "--force")).ShouldBe(1);

        _jira.IssueCount.ShouldBe(2);
    }

    [Fact]
    public async Task Csv_SendsNothingAndDoesNotOverwrite()
    {
        var path = Path.Combine(Path.GetTempPath(), $"planner-seed-{Guid.NewGuid():N}.csv");
        try
        {
            (await Run("--csv", path)).ShouldBe(0);
            (await Run("--csv", path)).ShouldBe(1);

            _jira.Requests.ShouldBeEmpty();
            (await File.ReadAllLinesAsync(path, TestContext.Current.CancellationToken)).Length.ShouldBe(Count + 1);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("--seed-rest", "--dry-run")]
    [InlineData("--delete")]
    public async Task BadArguments_AreRefused(params string[] args)
    {
        (await Run(args)).ShouldBe(1);

        _jira.Requests.ShouldBeEmpty();
    }

    private void AssertNoSecrets()
    {
        var text = _output.ToString();
        text.ShouldNotContain(StubJira.Token);
        text.ShouldNotContain(StubJira.Email);
    }

    // The tool disposes its client and with it the handler; the stand-in has to live for several runs.
    private sealed class Forwarder : DelegatingHandler
    {
        public Forwarder(StubJira inner)
            : base(new Shield(inner))
        {
        }

        private sealed class Shield : HttpMessageHandler
        {
            private readonly HttpMessageInvoker _invoker;

            public Shield(StubJira inner) => _invoker = new HttpMessageInvoker(inner, disposeHandler: false);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => _invoker.SendAsync(request, cancellationToken);
        }
    }
}
