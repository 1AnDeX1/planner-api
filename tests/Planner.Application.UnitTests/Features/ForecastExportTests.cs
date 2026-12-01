using System.Text;
using Microsoft.Extensions.Time.Testing;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>Plan 18, block 3: the file of "my forecasts": its bytes, its quoting, the protection from formulas and who gets it.</summary>
[Trait("UC", "UC-04")]
public class ForecastExportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ForecastExportRow Row(
        string title = "Export reports",
        string? key = null,
        ForecastStatus status = ForecastStatus.Ok,
        AbstainReason? reason = null,
        int? actual = null,
        ActualStatus actualStatus = ActualStatus.NotLinked,
        string? type = "story")
        => new(
            new DateTimeOffset(2026, 11, 3, 12, 5, 59, TimeSpan.FromHours(2)),
            title,
            type,
            key,
            status,
            reason,
            status == ForecastStatus.Ok ? 100 : null,
            status == ForecastStatus.Ok ? 200 : null,
            status == ForecastStatus.Ok ? 400 : null,
            300,
            actual,
            actualStatus);

    private static string Text(byte[] file) => new UTF8Encoding(false).GetString(file, 3, file.Length - 3);

    private static string[] Lines(params ForecastExportRow[] rows) => Text(ForecastCsv.Write(rows)).Split("\r\n");

    // ---- the file

    [Fact]
    public void TheFile_StartsWithTheByteOrderMark_ThenTheHeaders_SeparatedBySemicolons_WithCrLf()
    {
        var file = ForecastCsv.Write([]);

        file.Take(3).ShouldBe([0xEF, 0xBB, 0xBF]);
        Text(file).ShouldBe(
            "Дата (UTC);Заголовок;Тип;Ключ задачі;P15, хв;P50, хв;P85, хв;Моя оцінка, хв;Факт, хв;Результат;Причина відмови\r\n");
    }

    [Fact]
    public void ARow_HasTheDateInUtc_WholeNumbers_AndEmptyCellsForWhatIsNotKnown()
    {
        var lines = Lines(
            Row(key: "DEMO-7", actual: 250, actualStatus: ActualStatus.Available),
            Row(status: ForecastStatus.Abstained, reason: AbstainReason.TooFewIssues, type: null));

        lines[1].ShouldBe("2026-11-03 10:05;Export reports;story;DEMO-7;100;200;400;300;250;У межах діапазону;");
        lines[2].ShouldBe("2026-11-03 10:05;Export reports;;;;;;300;;Прогноз не побудовано;Замало схожих задач для надійного прогнозу.");
        lines.Length.ShouldBe(4);
        lines[3].ShouldBeEmpty();
    }

    [Theory]
    [InlineData(ForecastStatus.Abstained, null, null, ActualStatus.NotLinked, ForecastResultKind.NoForecast)]
    [InlineData(ForecastStatus.Abstained, "DEMO-1", 50, ActualStatus.Available, ForecastResultKind.NoForecast)]
    [InlineData(ForecastStatus.Ok, null, null, ActualStatus.NotLinked, ForecastResultKind.Unlinked)]
    [InlineData(ForecastStatus.Ok, "DEMO-1", null, ActualStatus.Unavailable, ForecastResultKind.NoFact)]
    [InlineData(ForecastStatus.Ok, "DEMO-1", null, ActualStatus.Pending, ForecastResultKind.Pending)]
    [InlineData(ForecastStatus.Ok, "DEMO-1", 99, ActualStatus.Available, ForecastResultKind.Below)]
    [InlineData(ForecastStatus.Ok, "DEMO-1", 100, ActualStatus.Available, ForecastResultKind.Within)]
    [InlineData(ForecastStatus.Ok, "DEMO-1", 400, ActualStatus.Available, ForecastResultKind.Within)]
    [InlineData(ForecastStatus.Ok, "DEMO-1", 401, ActualStatus.Available, ForecastResultKind.Above)]
    public void TheResult_IsWhatThePageShows(ForecastStatus status, string? key, int? actual, ActualStatus actualStatus, ForecastResultKind expected)
        => ForecastCsv.ResultOf(Row(key: key, status: status, actual: actual, actualStatus: actualStatus)).ShouldBe(expected);

    [Fact]
    public void EveryResultAndEveryReason_HasWordsOfItsOwn()
    {
        var results = Lines(
            Row(),
            Row(key: "D-1", actualStatus: ActualStatus.Unavailable),
            Row(key: "D-1", actualStatus: ActualStatus.Pending),
            Row(key: "D-1", actual: 1, actualStatus: ActualStatus.Available),
            Row(key: "D-1", actual: 200, actualStatus: ActualStatus.Available),
            Row(key: "D-1", actual: 999, actualStatus: ActualStatus.Available));

        results.Skip(1).SkipLast(1).Select(line => line.Split(';')[9]).ShouldBe(
            ["Без факту", "Факту не буде", "Очікуємо завершення", "Нижче діапазону", "У межах діапазону", "Вище діапазону"]);

        var reasons = Enum.GetValues<AbstainReason>()
            .Select(reason => Lines(Row(status: ForecastStatus.Abstained, reason: reason))[1].Split(';')[10])
            .ToList();
        reasons.ShouldAllBe(text => text.Length > 0);
        reasons.ShouldBeUnique();
    }

    // ---- quoting and formulas

    [Theory]
    [InlineData("plain text", "plain text")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("say \"yes\"", "\"say \"\"yes\"\"\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    [InlineData("two\r\nlines", "\"two\r\nlines\"")]
    [InlineData("a, b", "a, b")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void ACell_IsQuotedOnlyWhenItMustBe_AndItsQuotesAreDoubled(string? text, string expected)
        => ForecastCsv.Cell(text).ShouldBe(expected);

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+SUM(A1)", "'+SUM(A1)")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("\t=1", "'\t=1")]
    [InlineData("\r=1", "\"'\r=1\"")]
    [InlineData("\n=1", "\"'\n=1\"")]
    [InlineData("=HYPERLINK(\"http://x\";\"y\")", "\"'=HYPERLINK(\"\"http://x\"\";\"\"y\"\")\"")]
    [InlineData("a=1", "a=1")]
    public void ATextThatStartsAFormula_GetsAnApostrophe(string text, string expected)
        => ForecastCsv.Cell(text).ShouldBe(expected);

    [Fact]
    public void EveryTextCellOfARow_IsProtected_AndASeparatorInATextAddsNoCell()
    {
        var line = Lines(Row(title: "=cmd|' /C calc'!A0;x", type: "@type", key: "-DEMO", actualStatus: ActualStatus.Pending))[1];

        line.ShouldBe("2026-11-03 10:05;\"'=cmd|' /C calc'!A0;x\";'@type;'-DEMO;100;200;400;300;;Очікуємо завершення;");
    }

    // ---- who gets it

    private static (TrackerWorld World, Project Project, FakePredictionQueries Queries, ExportForecastsHandler Handler) Scene(Guid? caller = null)
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        var queries = new FakePredictionQueries(new InMemoryPredictionRepository());
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 3, 23, 30, 0, TimeSpan.Zero));
        var access = new FakeProjectAccess(new FakeCurrentUser(caller ?? world.UserId), world.Projects);
        return (world, project, queries, new ExportForecastsHandler(access, queries, time));
    }

    private static ExportForecastsQuery Query(Guid projectId, string? filter = null, string? search = null, DateTimeOffset? from = null, DateTimeOffset? to = null)
        => new(projectId, null, filter, search, from, to);

    [Fact]
    public async Task TheExport_AsksForTheCallersForecasts_AndNamesTheFileByTheDay()
    {
        var (world, project, queries, handler) = Scene();
        queries.ExportRows = [Row()];

        var result = await handler.HandleAsync(Query(project.Id), Ct);

        result.Value.FileName.ShouldBe("forecasts-2026-11-03.csv");
        result.Value.Content.ShouldBe(ForecastCsv.Write([Row()]));
        queries.ExportAsked!.Value.UserId.ShouldBe(world.UserId);
        queries.ExportAsked.Value.ProjectId.ShouldBe(project.Id);
        queries.ExportAsked.Value.Criteria.ShouldBe(new ForecastExportCriteria(ForecastListFilter.All, null, null, null));
    }

    [Theory]
    [InlineData("all", ForecastListFilter.All)]
    [InlineData("withFact", ForecastListFilter.WithFact)]
    [InlineData("unlinked", ForecastListFilter.Unlinked)]
    [InlineData("abstained", ForecastListFilter.Abstained)]
    public async Task TheFilters_ReachTheQuery_TheTextTrimmed_TheMomentsInUtc(string filter, ForecastListFilter expected)
    {
        var (_, project, queries, handler) = Scene();
        var from = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(2));

        await handler.HandleAsync(Query(project.Id, filter, "  звіт  ", from, from.AddDays(2)), Ct);

        var criteria = queries.ExportAsked!.Value.Criteria;
        criteria.Filter.ShouldBe(expected);
        criteria.Search.ShouldBe("звіт");
        criteria.From.ShouldBe(from);
        criteria.From!.Value.Offset.ShouldBe(TimeSpan.Zero);
        criteria.To!.Value.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public async Task ABlankSearch_DoesNotNarrow()
    {
        var (_, project, queries, handler) = Scene();

        await handler.HandleAsync(Query(project.Id, search: "   "), Ct);

        queries.ExportAsked!.Value.Criteria.Search.ShouldBeNull();
    }

    [Fact]
    public async Task AStranger_SeesNoProject_AndNothingIsAsked()
    {
        var (_, project, queries, handler) = Scene(Guid.NewGuid());

        var result = await handler.HandleAsync(Query(project.Id), Ct);

        result.Error!.Code.ShouldBe("project.not_found");
        result.Error.Type.ShouldBe(ErrorType.NotFound);
        queries.ExportAsked.ShouldBeNull();
    }

    [Theory]
    [InlineData("xlsx", null, 0, "Format", "invalid")]
    [InlineData("CSV", null, 0, "Format", "invalid")]
    [InlineData("csv", "linked", 0, "Filter", "invalid")]
    [InlineData(null, "WithFact", 0, "Filter", "invalid")]
    [InlineData(null, null, 201, "Search", "too_long")]
    public void Validator_RejectsAnUnknownFormatOrFilter_AndALongText(string? format, string? filter, int length, string field, string code)
    {
        var query = new ExportForecastsQuery(Guid.NewGuid(), format, filter, length == 0 ? null : new string('a', length), null, null);

        var result = new ExportForecastsValidator().Validate(query);

        result.Errors.Select(error => (error.PropertyName, error.ErrorCode)).ShouldBe([(field, code)]);
    }

    [Fact]
    public void Validator_AcceptsTheDefaults_AndATextOfTheLongestAllowedLength()
        => new ExportForecastsValidator().Validate(new ExportForecastsQuery(Guid.NewGuid(), "csv", "all", new string('a', 200), null, null))
            .IsValid.ShouldBeTrue();
}
