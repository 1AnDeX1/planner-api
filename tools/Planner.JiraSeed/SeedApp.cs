using System.Globalization;
using System.Text;
using Planner.Domain.Issues;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.JiraSeed;

/// <summary>The three modes of the tool. Everything from outside (arguments, variables, HTTP, output) is passed in.</summary>
internal sealed class SeedApp
{
    private readonly Func<string, string?> _variable;
    private readonly TextWriter _output;
    private readonly Func<HttpMessageHandler> _handler;

    public SeedApp(Func<string, string?> variable, TextWriter output, Func<HttpMessageHandler>? handler = null)
    {
        _variable = variable;
        _output = output;
        _handler = handler ?? (() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
    }

    /// <summary>0: done; 1: refused or failed; 2: the dry run found something that stops a seed.</summary>
    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        try
        {
            if (args.Contains("--help"))
            {
                await _output.WriteLineAsync(SeedArguments.Usage).ConfigureAwait(false);
                return 0;
            }

            var arguments = SeedArguments.Parse(args);
            var plan = SeedPlan.Build(arguments.Count);

            return arguments.Mode switch
            {
                SeedMode.Csv => await WriteCsvAsync(plan, arguments, ct).ConfigureAwait(false),
                SeedMode.SeedRest => await SeedAsync(plan, arguments, ct).ConfigureAwait(false),
                _ => await DryRunAsync(plan, arguments, ct).ConfigureAwait(false),
            };
        }
        catch (SeedException exception)
        {
            await _output.WriteLineAsync($"ПОМИЛКА: {exception.Message}").ConfigureAwait(false);
            return 1;
        }
    }

    private async Task<int> DryRunAsync(SeedPlan plan, SeedArguments arguments, CancellationToken ct)
    {
        await _output.WriteLineAsync("РЕЖИМ: --dry-run (нічого не створюється).").ConfigureAwait(false);
        await DescribeAsync(plan).ConfigureAwait(false);

        var missing = SeedSettings.Missing(_variable);
        if (missing.Count > 0)
        {
            await _output.WriteLineAsync($"\nПроєкт не перевірено: не задано {string.Join(", ", missing)}.").ConfigureAwait(false);
            return 0;
        }

        var settings = SeedSettings.Read(_variable);
        using var http = new HttpClient(_handler()) { Timeout = TimeSpan.FromSeconds(30) };
        var jira = new JiraClient(http, settings, new WriteGuard(settings.ProjectKey, allowWrites: false));
        var state = await new Preflight(jira, settings.ProjectKey).RunAsync(plan, ct).ConfigureAwait(false);
        await DescribeAsync(state).ConfigureAwait(false);
        await DescribeWritesAsync(plan, state, settings.ProjectKey).ConfigureAwait(false);

        if (state.ExistingIssueKeys.Count > 0 && !arguments.Force)
        {
            await _output.WriteLineAsync("Проєкт не порожній: --seed-rest потребуватиме --force.").ConfigureAwait(false);
        }

        return state.Blockers.Count > 0 ? 2 : 0;
    }

    private async Task<int> SeedAsync(SeedPlan plan, SeedArguments arguments, CancellationToken ct)
    {
        var settings = SeedSettings.Read(_variable);
        await _output.WriteLineAsync($"РЕЖИМ: --seed-rest, проєкт {settings.ProjectKey}.").ConfigureAwait(false);
        using var http = new HttpClient(_handler()) { Timeout = TimeSpan.FromSeconds(30) };
        var jira = new JiraClient(http, settings, new WriteGuard(settings.ProjectKey, allowWrites: true));
        var state = await new Preflight(jira, settings.ProjectKey).RunAsync(plan, ct).ConfigureAwait(false);
        await DescribeAsync(state).ConfigureAwait(false);

        var result = await new RestSeeder(jira, settings.ProjectKey, _output).RunAsync(plan, state, arguments.Force, ct).ConfigureAwait(false);

        await _output.WriteLineAsync(
            $"""

            ГОТОВО: компонентів створено {result.ComponentsCreated}; задач створено {result.IssuesCreated}, знайдено з минулого запуску {result.IssuesFound};
            worklog додано {result.WorklogsAdded}; переведено в Done {result.Completed}, з них без заданої резолюції {result.WithoutResolution}.
            Відповідність ключів (демо → Jira):
            """).ConfigureAwait(false);
        foreach (var chunk in result.Keys.Select(pair => $"{pair.Key}={pair.Value}").Chunk(8))
        {
            await _output.WriteLineAsync("  " + string.Join(' ', chunk)).ConfigureAwait(false);
        }

        return 0;
    }

    private async Task<int> WriteCsvAsync(SeedPlan plan, SeedArguments arguments, CancellationToken ct)
    {
        var path = Path.GetFullPath(arguments.CsvPath!);
        if (File.Exists(path))
        {
            throw new SeedException($"Файл {path} уже існує; його не перезаписую.");
        }

        var csv = CsvExport.Write(plan, arguments.WorklogAuthor, arguments.WorklogInMinutes);

        // Without a byte order mark: an importer may read it as part of the first column name.
        await File.WriteAllTextAsync(path, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct).ConfigureAwait(false);
        await _output.WriteLineAsync(
            $"""
            Записано {plan.Count} задач у {path}.
            Формат дат (UTC): {CsvExport.DatePattern}. Worklog у {(arguments.WorklogInMinutes ? "хвилинах" : "секундах")}.
            Спершу імпортуйте 2–3 рядки й перевірте дати та залогований час (docs/jira-smoke.md).
            """).ConfigureAwait(false);
        return 0;
    }

    private async Task DescribeAsync(SeedPlan plan)
    {
        var issues = plan.Issues;
        string Counts(IEnumerable<string> values)
            => string.Join(", ", values.GroupBy(v => v, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));

        var eligible = issues.Where(i => i.Category == FakeIssueCategory.Eligible).ToList();
        var logged = issues.Where(i => i.TimeSpentMinutes is not null).ToList();
        await _output.WriteLineAsync(string.Create(
            CultureInfo.InvariantCulture,
            $"""

            Джерело: демо-проєкт {SeedPlan.SourceProject} (seed {FakeDatasetSpec.Seed}); {plan.Count} із {plan.Candidates} завершених задач, рівномірно за датою завершення.
            Не беруться {plan.LeftOutInconsistent} задачі з неузгодженим знімком (у Jira такий стан не відтворити).

            Задач: {plan.Count}
              типи: {Counts(issues.Select(i => i.IssueType))}
              резолюції: {Counts(issues.Select(i => i.Resolution))}
              час: worklog і оцінка {issues.Count(i => i.TimeSpentMinutes is not null && i.OriginalEstimateMinutes is not null)}, лише worklog {issues.Count(i => i.TimeSpentMinutes is not null && i.OriginalEstimateMinutes is null)}, лише оцінка {issues.Count(i => i.TimeSpentMinutes is null && i.OriginalEstimateMinutes is not null)}, нічого {issues.Count(i => i.TimeSpentMinutes is null && i.OriginalEstimateMinutes is null)}
              компонентів: {plan.ComponentNames.Count} ({string.Join(", ", plan.ComponentNames)})
              міток (різних): {issues.SelectMany(i => i.Labels).Distinct(StringComparer.Ordinal).Count()}
              залогований час разом: {logged.Sum(i => i.TimeSpentMinutes!.Value) / 60.0:F0} год у {logged.Count} worklog, started від {logged.Min(i => i.WorkStartedAt):yyyy-MM-dd} до {logged.Max(i => i.WorkStartedAt):yyyy-MM-dd}

            Очікування від імпорту в Planner (якщо резолюції відтворяться):
              придатних {eligible.Count}: з worklog {eligible.Count(i => i.TargetSource == Planner.Domain.Issues.TargetSource.Worklog)}, лише з оцінкою {eligible.Count(i => i.TargetSource == Planner.Domain.Issues.TargetSource.Estimate)}
              за типами: {Counts(eligible.Select(i => i.IssueType))}
              виключена резолюція {issues.Count(i => i.Category == FakeIssueCategory.ExcludedResolution)}, нижче порога {issues.Count(i => i.Category == FakeIssueCategory.BelowMinThreshold)}, без часу {issues.Count(i => i.Category == FakeIssueCategory.NoTarget)}

            Перші 8 задач (порядок створення):
            """)).ConfigureAwait(false);

        foreach (var issue in issues.Take(8))
        {
            var time = $"worklog {issue.TimeSpentMinutes?.ToString(CultureInfo.InvariantCulture) ?? "-"} хв, оцінка {issue.OriginalEstimateMinutes?.ToString(CultureInfo.InvariantCulture) ?? "-"} хв";
            await _output.WriteLineAsync($"  {issue.SourceKey} [{issue.IssueType}] {issue.Summary} | {string.Join('/', issue.Components)} | {string.Join('/', issue.Labels)} | {time} | {issue.Resolution}").ConfigureAwait(false);
        }
    }

    private async Task DescribeAsync(ProjectState state)
    {
        await _output.WriteLineAsync("\nПеревірка проєкту (лише GET):").ConfigureAwait(false);
        foreach (var finding in state.Findings)
        {
            await _output.WriteLineAsync($"  {finding}").ConfigureAwait(false);
        }

        foreach (var warning in state.Warnings)
        {
            await _output.WriteLineAsync($"  УВАГА: {warning}").ConfigureAwait(false);
        }

        foreach (var blocker in state.Blockers)
        {
            await _output.WriteLineAsync($"  ПЕРЕШКОДА: {blocker}").ConfigureAwait(false);
        }
    }

    private async Task DescribeWritesAsync(SeedPlan plan, ProjectState state, string projectKey)
    {
        var components = plan.ComponentNames.Count(name => !state.ComponentIds.ContainsKey(name));
        var worklogs = plan.Issues.Count(i => i.TimeSpentMinutes is not null);
        await _output.WriteLineAsync(
            $"""

            Що зробить --seed-rest у проєкті {projectKey} (лише POST, нічого не змінюється й не видаляється):
              POST /rest/api/3/component                  × {components}
              POST /rest/api/3/issue                      × {plan.Count}  (з прихованою позначкою {JiraRequests.MarkerProperty})
              POST /rest/api/3/issue/{"{key}"}/worklog          × {worklogs}
              POST /rest/api/3/issue/{"{key}"}/transitions      × {plan.Count}
              разом запитів на запис: {components + (2 * plan.Count) + worklogs}
            Дати created і resolutiondate Jira поставить моментом запуску.
            """).ConfigureAwait(false);
    }
}
