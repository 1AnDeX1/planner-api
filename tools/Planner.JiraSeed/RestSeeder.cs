using System.Text.Json;

namespace Planner.JiraSeed;

/// <summary>What a seed did.</summary>
internal sealed record SeedResult(
    IReadOnlyDictionary<string, string> Keys,
    int ComponentsCreated,
    int IssuesCreated,
    int IssuesFound,
    int WorklogsAdded,
    int Completed,
    int WithoutResolution);

/// <summary>
/// Creates the plan in Jira: the missing components, the issues in the order of creation, then for each, in the order of completion, its
/// worklog and the move to done. An issue carries a mark with its source key, so a second run creates only what is missing. Nothing is
/// updated or deleted.
/// </summary>
internal sealed class RestSeeder
{
    private readonly JiraClient _jira;
    private readonly string _projectKey;
    private readonly TextWriter _output;

    public RestSeeder(JiraClient jira, string projectKey, TextWriter output)
    {
        _jira = jira;
        _projectKey = projectKey;
        _output = output;
    }

    private sealed record Progress(string Key, bool IsDone, bool HasWorklog);

    public async Task<SeedResult> RunAsync(SeedPlan plan, ProjectState state, bool force, CancellationToken ct)
    {
        if (state.Blockers.Count > 0)
        {
            throw new SeedException("Є перешкоди (див. вище). Нічого не створено.");
        }

        if (state.ExistingIssueKeys.Count > 0 && !force)
        {
            throw new SeedException($"Проєкт {_projectKey} не порожній ({state.ExistingIssueKeys.Count} задач). Без --force нічого не створюється.");
        }

        var progress = await ReadMarkedAsync(state.ExistingIssueKeys, ct).ConfigureAwait(false);
        var found = plan.Issues.Count(issue => progress.ContainsKey(issue.SourceKey));
        if (found > 0)
        {
            await _output.WriteLineAsync($"Знайдено позначених задач із попереднього запуску: {found}; їх не створюю вдруге.").ConfigureAwait(false);
        }

        var componentsCreated = await CreateComponentsAsync(plan, state, ct).ConfigureAwait(false);

        var created = 0;
        foreach (var issue in plan.Issues.Where(issue => !progress.ContainsKey(issue.SourceKey)))
        {
            var components = issue.Components.Select(name => state.ComponentIds[name]).ToList();
            var body = JiraRequests.Issue(_projectKey, issue, state.IssueTypeIds[issue.IssueType], components);
            var answer = await _jira.PostAsync(JiraRequests.IssuePath, body, ct).ConfigureAwait(false);
            var key = answer.Text("key") ?? throw new SeedException($"Jira не повернула ключ створеної задачі ({issue.SourceKey}).");

            _jira.Guard.Own(key);
            progress[issue.SourceKey] = new Progress(key, false, false);
            created++;
            await _output.WriteLineAsync($"  створено {key} ← {issue.SourceKey}").ConfigureAwait(false);

            // Without a readable mark a second run could not tell its own issues, so the first one is checked before the rest follow.
            if (created == 1 && await ReadMarkAsync(key, ct).ConfigureAwait(false) is not { } mark)
            {
                throw new SeedException($"Позначку задачі {key} не вдалося прочитати назад. Зупинено, щоб не наплодити дублікатів.");
            }
        }

        var worklogs = 0;
        var completed = 0;
        var withoutResolution = 0;
        var worklogQuery = state.CanAdminister ? "?adjustEstimate=leave&notifyUsers=false" : "?adjustEstimate=leave";
        foreach (var issue in plan.InCompletionOrder)
        {
            var current = progress[issue.SourceKey];

            // The worklog goes first: a workflow may forbid editing an issue that is done.
            if (issue.TimeSpentMinutes is not null && !current.HasWorklog)
            {
                await _jira.PostAsync(JiraRequests.WorklogPath(current.Key) + worklogQuery, JiraRequests.Worklog(issue), ct).ConfigureAwait(false);
                worklogs++;
            }

            if (current.IsDone)
            {
                continue;
            }

            var transitions = await _jira.GetAsync($"{JiraRequests.TransitionsPath(current.Key)}?expand=transitions.fields", ct).ConfigureAwait(false);
            var done = DoneTransition.Pick(transitions)
                       ?? throw new SeedException($"Для {current.Key} немає переходу в статус категорії Done.");

            var resolution = done.AcceptsResolution ? state.Resolutions.GetValueOrDefault(issue.Resolution) : null;
            if (resolution is null)
            {
                withoutResolution++;
            }

            await _jira.PostAsync(JiraRequests.TransitionsPath(current.Key), JiraRequests.Transition(done.Id, resolution), ct).ConfigureAwait(false);
            completed++;
            if (completed % 20 == 0)
            {
                await _output.WriteLineAsync($"  завершено {completed}").ConfigureAwait(false);
            }
        }

        var keys = plan.Issues.ToDictionary(issue => issue.SourceKey, issue => progress[issue.SourceKey].Key, StringComparer.Ordinal);
        return new SeedResult(keys, componentsCreated, created, found, worklogs, completed, withoutResolution);
    }

    private async Task<int> CreateComponentsAsync(SeedPlan plan, ProjectState state, CancellationToken ct)
    {
        var created = 0;
        foreach (var name in plan.ComponentNames.Where(name => !state.ComponentIds.ContainsKey(name)))
        {
            var answer = await _jira.PostAsync(JiraRequests.ComponentPath, JiraRequests.Component(_projectKey, name), ct).ConfigureAwait(false);
            state.ComponentIds[name] = answer.Text("id") ?? throw new SeedException($"Jira не повернула id компонента '{name}'.");
            created++;
            await _output.WriteLineAsync($"  створено компонент {name}").ConfigureAwait(false);
        }

        return created;
    }

    /// <summary>The issues of the project an earlier run created, by source key. Only those become the tool's own.</summary>
    private async Task<Dictionary<string, Progress>> ReadMarkedAsync(IReadOnlyList<string> keys, CancellationToken ct)
    {
        var marked = new Dictionary<string, Progress>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (await ReadMarkAsync(key, ct).ConfigureAwait(false) is not { } mark)
            {
                continue;
            }

            if (!marked.TryAdd(mark.Source, mark.Progress))
            {
                throw new SeedException($"Задачі {marked[mark.Source].Key} і {key} мають ту саму позначку {mark.Source}.");
            }

            _jira.Guard.Own(key);
        }

        return marked;
    }

    private async Task<(string Source, Progress Progress)?> ReadMarkAsync(string key, CancellationToken ct)
    {
        var path = $"{JiraRequests.IssuePath}/{Uri.EscapeDataString(key)}?fields=status,timespent&properties={JiraRequests.MarkerProperty}";
        var issue = await _jira.GetAsync(path, ct).ConfigureAwait(false);
        if (issue.Property("properties")?.Property(JiraRequests.MarkerProperty)?.Text("source") is not { } source)
        {
            return null;
        }

        var fields = issue.Property("fields");
        var done = fields?.Property("status")?.Property("statusCategory")?.Text("key") == "done";
        var logged = fields?.Property("timespent") is { ValueKind: JsonValueKind.Number } spent && spent.GetDecimal() > 0;
        return (source, new Progress(key, done, logged));
    }
}
