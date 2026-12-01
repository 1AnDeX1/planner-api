using System.Net;
using System.Text;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Feedback;

/// <summary>A reader of the file as a spreadsheet reads it: <c>;</c> between the cells, quoted cells with doubled quotes, CRLF rows.</summary>
internal static class SemicolonCsv
{
    public static List<string[]> Parse(string text)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"')
                {
                    cell.Append(c);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                }
            }
            else if (c == '"' && cell.Length == 0)
            {
                quoted = true;
            }
            else if (c == ';')
            {
                row.Add(cell.ToString());
                cell.Clear();
            }
            else if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                row.Add(cell.ToString());
                cell.Clear();
                rows.Add([.. row]);
                row.Clear();
                i++;
            }
            else
            {
                cell.Append(c);
            }
        }

        quoted.ShouldBeFalse("a quoted cell was not closed");
        cell.Length.ShouldBe(0, "the file ends with a row break");
        row.ShouldBeEmpty();
        return rows;
    }
}

/// <summary>Plan 18, block 3, over PostgreSQL and HTTP: the file, its filters against the list, and nobody else's forecasts in it.</summary>
[Trait("UC", "UC-04")]
[Collection(FeedbackTestGroup.Name)]
public class ForecastExportApiTests
{
    private const int Title = 1;
    private const int Type = 2;
    private const int Key = 3;
    private const int P15 = 4;
    private const int P50 = 5;
    private const int P85 = 6;
    private const int Estimate = 7;
    private const int Fact = 8;
    private const int Result = 9;
    private const int Reason = 10;

    private static readonly string[] Components = ["export"];

    private static readonly string[] Labels = ["export", "files"];

    private static readonly string[] Headers =
        ["Дата (UTC)", "Заголовок", "Тип", "Ключ задачі", "P15, хв", "P50, хв", "P85, хв", "Моя оцінка, хв", "Факт, хв", "Результат", "Причина відмови"];

    private readonly FeedbackFixture _fixture;

    public ForecastExportApiTests(FeedbackFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<string[]>> ExportAsync(FeedbackWorld w, Registered user, string query = "")
    {
        var response = await w.SendAsync(user, HttpMethod.Get, w.ForecastsUrl("/export" + query));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var bytes = await response.Content.ReadAsByteArrayAsync(Ct);
        bytes.Take(3).ShouldBe([0xEF, 0xBB, 0xBF], "the byte order mark");
        var rows = SemicolonCsv.Parse(new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3));
        rows.ShouldAllBe(row => row.Length == 11);
        return rows;
    }

    /// <summary>The titles of the exported forecasts, the header left out.</summary>
    private static async Task<List<string>> TitlesAsync(FeedbackWorld w, Registered user, string query = "")
        => [.. (await ExportAsync(w, user, query)).Skip(1).Select(row => row[Title])];

    private static async Task<Guid> ForecastAsync(FeedbackWorld w, Registered user, string title, string issueType = "story")
    {
        using var json = await w.CreateForecastAsync(user, new
        {
            title,
            issueType,
            components = Components,
            labels = Labels,
            userEstimateMinutes = 300,
        });
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static string At(DateTimeOffset moment) => Uri.EscapeDataString(moment.ToString("O", System.Globalization.CultureInfo.InvariantCulture));

    [DockerFact]
    public async Task TheFile_IsACsvAttachmentOfTheCallersForecasts_WithTheNumbersOfTheList()
    {
        var w = await _fixture.NewWorldAsync();
        var developer = w.Developers[0];
        var issues = await w.EligibleIssuesAsync();
        var linked = await ForecastAsync(w, developer, "Export download csv archive dump");
        int actual;
        using (var json = await w.LinkOkAsync(developer, linked, issues[0].Key))
        {
            actual = json.RootElement.GetProperty("actual").GetProperty("effortMinutes").GetInt32();
        }

        await ForecastAsync(w, developer, "Export download of an unknown type", "epic");
        await ForecastAsync(w, w.Lead, "Export download csv of the team lead");

        var response = await w.SendAsync(developer, HttpMethod.Get, w.ForecastsUrl("/export?format=csv"));
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/csv");
        response.Content.Headers.ContentType.CharSet.ShouldBe("utf-8");
        response.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment");
        response.Content.Headers.ContentDisposition.FileName!.ShouldMatch(@"^forecasts-\d{4}-\d{2}-\d{2}\.csv$");
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();

        var rows = await ExportAsync(w, developer);
        rows[0].ShouldBe(Headers);
        rows.Count.ShouldBe(3, "the header and the two forecasts of the developer; the team lead's is not theirs");

        // Newest first, as the list.
        var refusal = rows[1];
        refusal[Type].ShouldBe("epic");
        refusal[P50].ShouldBeEmpty();
        refusal[Result].ShouldBe("Прогноз не побудовано");
        refusal[Reason].ShouldBe("У проєкті немає придатних завершених задач цього типу.");

        using var list = await w.GetJsonAsync(developer, w.ForecastsUrl());
        var item = list.RootElement.GetProperty("items")[1];
        var row = rows[2];
        row[Key].ShouldBe(issues[0].Key);
        row[P15].ShouldBe(item.GetProperty("p15Minutes").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture));
        row[P50].ShouldBe(item.GetProperty("p50Minutes").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture));
        row[P85].ShouldBe(item.GetProperty("p85Minutes").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture));
        row[Estimate].ShouldBe("300");
        row[Fact].ShouldBe(actual.ToString(System.Globalization.CultureInfo.InvariantCulture));
        row[Result].ShouldBeOneOf("Нижче діапазону", "У межах діапазону", "Вище діапазону");
        row[Reason].ShouldBeEmpty();

        // The team lead gets their own forecast only: a role gives no access to another author's.
        (await TitlesAsync(w, w.Lead)).ShouldBe(["Export download csv of the team lead"]);
    }

    [DockerFact]
    public async Task SeparatorsQuotesLineBreaksAndFormulas_SurviveTheFile()
    {
        var w = await _fixture.NewWorldAsync();
        var developer = w.Developers[0];
        string[] titles =
        [
            "Export; download \"csv\" archive",
            "Export download\nsecond line",
            "=HYPERLINK(\"http://evil.example\";\"export download\")",
            "+export download",
            "-export download",
            "@export download",
        ];
        foreach (var title in titles)
        {
            await ForecastAsync(w, developer, title);
        }

        var exported = await TitlesAsync(w, developer);

        exported.ShouldBe(
        [
            "'@export download",
            "'-export download",
            "'+export download",
            "'=HYPERLINK(\"http://evil.example\";\"export download\")",
            "Export download\nsecond line",
            "Export; download \"csv\" archive",
        ]);
    }

    [DockerFact]
    public async Task TheFilters_NarrowTheFileAsThePageDoes()
    {
        var w = await _fixture.NewWorldAsync();
        var developer = w.Developers[0];
        var issues = await w.EligibleIssuesAsync();
        var open = FeedbackWorld.OpenKeys()[0];

        try
        {
            var start = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
            DateTimeOffset Day(int day) => start.AddDays(day - 1);

            _fixture.Factory.Time.Set(Day(1));
            var withFact = await ForecastAsync(w, developer, "Звіт: export download with a fact");
            using (await w.LinkOkAsync(developer, withFact, issues[0].Key))
            {
            }

            _fixture.Factory.Time.Set(Day(2));
            var waiting = await ForecastAsync(w, developer, "Export download waiting");
            using (await w.LinkOkAsync(developer, waiting, open))
            {
            }

            _fixture.Factory.Time.Set(Day(3));
            await ForecastAsync(w, developer, "ЗВІТ export download unlinked 100%");

            _fixture.Factory.Time.Set(Day(4));
            await ForecastAsync(w, developer, "Export download refused", "epic");

            const string Fact = "Звіт: export download with a fact";
            const string Waiting = "Export download waiting";
            const string Unlinked = "ЗВІТ export download unlinked 100%";
            const string Refused = "Export download refused";

            (await TitlesAsync(w, developer)).ShouldBe([Refused, Unlinked, Waiting, Fact]);
            (await TitlesAsync(w, developer, "?filter=all")).ShouldBe([Refused, Unlinked, Waiting, Fact]);
            (await TitlesAsync(w, developer, "?filter=withFact")).ShouldBe([Fact]);
            (await TitlesAsync(w, developer, "?filter=unlinked")).ShouldBe([Refused, Unlinked]);
            (await TitlesAsync(w, developer, "?filter=abstained")).ShouldBe([Refused]);

            // The text: in the title or in the key, whatever the case (Cyrillic too); % and _ are letters like any other.
            (await TitlesAsync(w, developer, "?search=" + Uri.EscapeDataString("звіт"))).ShouldBe([Unlinked, Fact]);
            (await TitlesAsync(w, developer, "?search=" + Uri.EscapeDataString(open.ToLowerInvariant()))).ShouldBe([Waiting]);
            (await TitlesAsync(w, developer, "?search=" + Uri.EscapeDataString("100%"))).ShouldBe([Unlinked]);
            (await TitlesAsync(w, developer, "?search=" + Uri.EscapeDataString("_"))).ShouldBeEmpty();

            // The moments: from is included, to is not.
            (await TitlesAsync(w, developer, $"?from={At(Day(2))}&to={At(Day(4))}")).ShouldBe([Unlinked, Waiting]);
            (await TitlesAsync(w, developer, $"?from={At(Day(4))}")).ShouldBe([Refused]);
            (await TitlesAsync(w, developer, $"?to={At(Day(2))}")).ShouldBe([Fact]);

            // Filters together; nothing found is a file with the headers only.
            (await TitlesAsync(w, developer, $"?filter=unlinked&search=export&to={At(Day(4))}")).ShouldBe([Unlinked]);
            (await ExportAsync(w, developer, "?search=nothing-like-this")).Count.ShouldBe(1);

            // Nobody else's, whatever the filters say.
            (await TitlesAsync(w, w.Lead, "?search=export&userId=" + developer.UserId)).ShouldBeEmpty();
        }
        finally
        {
            _fixture.Factory.Time.Set(null);
        }
    }

    [DockerFact]
    public async Task TheSearchText_OfAnExport_IsNeverWrittenToTheLog()
    {
        var w = await _fixture.NewWorldAsync();
        var developer = w.Developers[0];
        await ForecastAsync(w, developer, "Export download of a private title");
        var url = w.ForecastsUrl("/export?search=");
        const string Found = "zqxfoundmarker";
        const string TooLong = "zqxtoolongmarker";
        const string Anonymous = "zqxanonymousmarker";
        var mark = _fixture.Factory.Logs.Mark();

        // A success, a refused parameter and a request without a token: none of them may put the query into the log.
        (await w.SendAsync(developer, HttpMethod.Get, url + Found)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await w.SendAsync(developer, HttpMethod.Get, url + TooLong + new string('a', 200))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await w.SendAsync(null, HttpMethod.Get, url + Anonymous)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var events = _fixture.Factory.Logs.EventsSince(mark);
        events.ShouldContain(logged => logged.Rendered.Contains("/forecasts/export", StringComparison.Ordinal), "the request log has the path");
        events.ShouldNotContainSecrets(("search of a success", Found), ("search of a refusal", TooLong), ("search without a token", Anonymous), ("query", "search="));
    }

    [DockerFact]
    public async Task TheExport_NeedsAMember_AndKnownParameters()
    {
        var w = await _fixture.NewWorldAsync();
        var stranger = await w.World.Client.RegisterAsync();
        var url = w.ForecastsUrl("/export");

        (await w.SendAsync(null, HttpMethod.Get, url)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await (await w.SendAsync(stranger, HttpMethod.Get, url)).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await w.SendAsync(w.Lead, HttpMethod.Get, url + "?format=xlsx")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "format", "invalid");
        await (await w.SendAsync(w.Lead, HttpMethod.Get, url + "?filter=linked")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "filter", "invalid");
        await (await w.SendAsync(w.Lead, HttpMethod.Get, url + "?search=" + new string('a', 201))).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "search", "too_long");
        await (await w.SendAsync(w.Lead, HttpMethod.Get, url + "?from=yesterday")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "from", "invalid_format");
    }
}
