using System.Globalization;
using System.Text.Json;

namespace Planner.JiraSeed;

/// <summary>What the project looks like before anything is written. Read with <c>GET</c> only.</summary>
internal sealed class ProjectState
{
    /// <summary>Lines for the user: what was found.</summary>
    public List<string> Findings { get; } = [];

    /// <summary>Things that would make the seed differ from the plan.</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>Reasons not to write anything.</summary>
    public List<string> Blockers { get; } = [];

    /// <summary>Issue type name of the plan → id in the project.</summary>
    public Dictionary<string, string> IssueTypeIds { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Component name → id, those the project already has.</summary>
    public Dictionary<string, string> ComponentIds { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Resolution of the plan → resolution of the site; absent when the site has none for it.</summary>
    public Dictionary<string, string> Resolutions { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> ExistingIssueKeys { get; } = [];

    public bool CanAdminister { get; set; }
}

internal sealed class Preflight
{
    private static readonly string[] Permissions =
        ["BROWSE_PROJECTS", "CREATE_ISSUES", "TRANSITION_ISSUES", "RESOLVE_ISSUES", "WORK_ON_ISSUES", "ADMINISTER_PROJECTS"];

    private static readonly string[] Needed = ["BROWSE_PROJECTS", "CREATE_ISSUES", "TRANSITION_ISSUES", "WORK_ON_ISSUES"];

    private readonly JiraClient _jira;
    private readonly string _projectKey;

    public Preflight(JiraClient jira, string projectKey)
    {
        _jira = jira;
        _projectKey = projectKey;
    }

    public async Task<ProjectState> RunAsync(SeedPlan plan, CancellationToken ct)
    {
        var state = new ProjectState();
        var key = Uri.EscapeDataString(_projectKey);

        // The project first: wrong credentials or a wrong key end here with one clear message.
        var project = await _jira.GetAsync($"/rest/api/3/project/{key}", ct).ConfigureAwait(false);
        if (project.Text("key") != _projectKey)
        {
            throw new SeedException($"Проєкт {_projectKey} не знайдено під цим ключем.");
        }

        state.Findings.Add($"Проєкт {_projectKey}: тип {project.Text("projectTypeKey") ?? "?"}, стиль {project.Text("style") ?? "?"}, виконавець за замовчуванням {project.Text("assigneeType") ?? "?"}.");

        await PermissionsAsync(plan, state, key, ct).ConfigureAwait(false);
        await TimeTrackingAsync(state, ct).ConfigureAwait(false);
        await IssueTypesAsync(plan, state, key, ct).ConfigureAwait(false);
        await ComponentsAsync(plan, state, key, ct).ConfigureAwait(false);
        await ResolutionsAsync(plan, state, ct).ConfigureAwait(false);
        await ExistingIssuesAsync(state, ct).ConfigureAwait(false);
        await TransitionsAsync(state, ct).ConfigureAwait(false);
        return state;
    }

    private async Task PermissionsAsync(SeedPlan plan, ProjectState state, string key, CancellationToken ct)
    {
        var answer = await _jira.TryGetAsync($"/rest/api/3/mypermissions?projectKey={key}&permissions={string.Join(',', Permissions)}", ct).ConfigureAwait(false);
        if (!answer.IsSuccess || answer.Body.Property("permissions") is not { } permissions)
        {
            state.Warnings.Add($"Права не перевірено (відповідь {(int)answer.Status}).");
            return;
        }

        var granted = Permissions.ToDictionary(name => name, name => permissions.Property(name)?.Flag("havePermission") == true, StringComparer.Ordinal);
        state.Findings.Add("Права: " + string.Join(", ", granted.Select(p => $"{p.Key}={(p.Value ? "так" : "ні")}")) + ".");
        state.CanAdminister = granted["ADMINISTER_PROJECTS"];

        foreach (var name in Needed.Where(name => !granted[name]))
        {
            state.Blockers.Add($"Немає права {name}.");
        }
    }

    private async Task TimeTrackingAsync(ProjectState state, CancellationToken ct)
    {
        var configuration = await _jira.TryGetAsync("/rest/api/3/configuration", ct).ConfigureAwait(false);
        var enabled = configuration.IsSuccess ? configuration.Body.Flag("timeTrackingEnabled") : null;
        switch (enabled)
        {
            case true:
                state.Findings.Add("Time tracking: увімкнено.");
                break;
            case false:
                state.Blockers.Add("Time tracking вимкнено на сайті.");
                break;
            default:
                state.Warnings.Add($"Стан time tracking не перевірено (відповідь {(int)configuration.Status}).");
                break;
        }

        var options = await _jira.TryGetAsync("/rest/api/3/configuration/timetracking/options", ct).ConfigureAwait(false);
        if (options.IsSuccess)
        {
            string Number(string name) => options.Body.Property(name) is { ValueKind: JsonValueKind.Number } n ? n.GetRawText() : "?";
            state.Findings.Add($"Налаштування часу: годин у дні {Number("workingHoursPerDay")}, днів у тижні {Number("workingDaysPerWeek")}, одиниця за замовчуванням {options.Body.Text("defaultUnit") ?? "?"}.");
        }
    }

    private async Task IssueTypesAsync(SeedPlan plan, ProjectState state, string key, CancellationToken ct)
    {
        var page = await _jira.GetAsync($"/rest/api/3/issue/createmeta/{key}/issuetypes?maxResults=50", ct).ConfigureAwait(false);
        var types = page.Items("issueTypes").Concat(page.Items("createMetaIssueType"))
            .Where(type => type.Flag("subtask") != true && type.Text("id") is not null && type.Text("name") is not null)
            .ToDictionary(type => type.Text("name")!, type => type.Text("id")!, StringComparer.OrdinalIgnoreCase);
        state.Findings.Add($"Типи задач: {string.Join(", ", types.Keys)}.");

        foreach (var name in plan.IssueTypeNames)
        {
            if (!types.TryGetValue(name, out var id))
            {
                state.Blockers.Add($"У проєкті немає типу задачі '{name}'.");
                continue;
            }

            state.IssueTypeIds[name] = id;
            await CreateFieldsAsync(plan, state, key, name, id, ct).ConfigureAwait(false);
        }
    }

    private async Task CreateFieldsAsync(SeedPlan plan, ProjectState state, string key, string type, string typeId, CancellationToken ct)
    {
        var answer = await _jira.TryGetAsync($"/rest/api/3/issue/createmeta/{key}/issuetypes/{Uri.EscapeDataString(typeId)}?maxResults=200", ct).ConfigureAwait(false);
        var fields = answer.IsSuccess ? answer.Body.Items("fields").Concat(answer.Body.Items("values")).ToList() : [];
        if (fields.Count == 0)
        {
            state.Warnings.Add($"Поля екрана створення для '{type}' не перевірено (відповідь {(int)answer.Status}).");
            return;
        }

        var ids = fields.Select(f => f.Text("fieldId") ?? f.Text("key")).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var issues = plan.Issues.Where(issue => string.Equals(issue.IssueType, type, StringComparison.OrdinalIgnoreCase)).ToList();
        var needed = new List<string> { "summary" };
        if (issues.Any(i => i.Description.Length > 0))
        {
            needed.Add("description");
        }

        if (issues.Any(i => i.Components.Count > 0))
        {
            needed.Add("components");
        }

        if (issues.Any(i => i.Labels.Count > 0))
        {
            needed.Add("labels");
        }

        if (issues.Any(i => i.OriginalEstimateMinutes is not null))
        {
            needed.Add("timetracking");
        }

        var absent = needed.Where(field => !ids.Contains(field)).ToList();
        if (absent.Count > 0)
        {
            state.Blockers.Add($"На екрані створення '{type}' немає полів: {string.Join(", ", absent)}.");
        }

        var required = fields
            .Where(f => f.Flag("required") == true && f.Flag("hasDefaultValue") != true)
            .Select(f => f.Text("fieldId") ?? f.Text("key") ?? "?")
            .Where(id => id is not ("summary" or "project" or "issuetype") && !needed.Contains(id))
            .ToList();
        if (required.Count > 0)
        {
            state.Blockers.Add($"Тип '{type}' вимагає полів, які інструмент не заповнює: {string.Join(", ", required)}.");
        }
    }

    private async Task ComponentsAsync(SeedPlan plan, ProjectState state, string key, CancellationToken ct)
    {
        var answer = await _jira.GetAsync($"/rest/api/3/project/{key}/components", ct).ConfigureAwait(false);
        if (answer.ValueKind == JsonValueKind.Array)
        {
            foreach (var component in answer.EnumerateArray())
            {
                if (component.Text("name") is { } name && component.Text("id") is { } id)
                {
                    state.ComponentIds.TryAdd(name, id);
                }
            }
        }

        var missing = plan.ComponentNames.Count(name => !state.ComponentIds.ContainsKey(name));
        state.Findings.Add($"Компоненти: у проєкті {state.ComponentIds.Count}, бракує {missing}.");
        if (missing > 0 && !state.CanAdminister)
        {
            state.Blockers.Add($"Немає права ADMINISTER_PROJECTS, тож {missing} компонентів не створити.");
        }
    }

    private async Task ResolutionsAsync(SeedPlan plan, ProjectState state, CancellationToken ct)
    {
        var answer = await _jira.TryGetAsync("/rest/api/3/resolution/search?maxResults=100", ct).ConfigureAwait(false);
        var names = answer.IsSuccess ? answer.Body.Items("values").Select(r => r.Text("name")).OfType<string>().ToList() : [];
        if (names.Count == 0)
        {
            state.Warnings.Add($"Список резолюцій не прочитано (відповідь {(int)answer.Status}).");
            return;
        }

        state.Findings.Add($"Резолюції сайту: {string.Join(", ", names)}.");

        foreach (var wanted in plan.Issues.Select(i => i.Resolution).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var found = names.FirstOrDefault(n => string.Equals(n, wanted, StringComparison.OrdinalIgnoreCase));
            if (found is null && wanted == "Won't Fix")
            {
                found = names.FirstOrDefault(n => string.Equals(n.Replace('’', '\''), "Won't Do", StringComparison.OrdinalIgnoreCase));
                if (found is not null)
                {
                    state.Warnings.Add($"Резолюції 'Won't Fix' немає, замість неї '{found}' (Planner за замовчуванням виключає обидві).");
                }
            }

            if (found is null)
            {
                state.Warnings.Add($"Резолюції '{wanted}' на сайті немає: такі задачі закриються без неї.");
                continue;
            }

            state.Resolutions[wanted] = found;
        }
    }

    private async Task ExistingIssuesAsync(ProjectState state, CancellationToken ct)
    {
        var jql = Uri.EscapeDataString($"project = \"{_projectKey}\" ORDER BY created ASC");
        string? token = null;
        for (var page = 0; page < 100; page++)
        {
            var path = $"/rest/api/3/search/jql?jql={jql}&fields=created&maxResults=100"
                       + (token is null ? string.Empty : $"&nextPageToken={Uri.EscapeDataString(token)}");
            var answer = await _jira.GetAsync(path, ct).ConfigureAwait(false);
            state.ExistingIssueKeys.AddRange(answer.Items("issues").Select(i => i.Text("key")).OfType<string>());

            var next = answer.Text("nextPageToken");
            if (next is null || next == token || answer.Flag("isLast") == true)
            {
                var shown = string.Join(", ", state.ExistingIssueKeys.Take(5)) + (state.ExistingIssueKeys.Count > 5 ? ", …" : string.Empty);
                state.Findings.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Задач у проєкті зараз: {state.ExistingIssueKeys.Count}{(shown.Length > 0 ? $" ({shown})" : string.Empty)}."));
                return;
            }

            token = next;
        }

        throw new SeedException("Перелік задач проєкту не закінчується.");
    }

    /// <summary>The transitions of an existing issue show whether a resolution can be set when an issue is moved to done. Only read.</summary>
    private async Task TransitionsAsync(ProjectState state, CancellationToken ct)
    {
        if (state.ExistingIssueKeys.Count == 0)
        {
            state.Findings.Add("Переходи статусів наперед перевірити нема на чому (проєкт порожній).");
            return;
        }

        var key = state.ExistingIssueKeys[0];
        var answer = await _jira.TryGetAsync($"{JiraRequests.TransitionsPath(key)}?expand=transitions.fields", ct).ConfigureAwait(false);
        if (!answer.IsSuccess)
        {
            state.Warnings.Add($"Переходи статусів не перевірено (відповідь {(int)answer.Status}).");
            return;
        }

        if (DoneTransition.Pick(answer.Body) is not { } done)
        {
            state.Blockers.Add($"З поточного статусу {key} немає переходу в статус категорії Done.");
            return;
        }

        state.Findings.Add($"Перехід у Done (перевірено читанням {key}): '{done.Name}', поле resolution на переході: {(done.AcceptsResolution ? "є" : "немає")}.");
        if (!done.AcceptsResolution)
        {
            state.Warnings.Add("Резолюцію при переході задати не можна: виключені резолюції (Won't Fix, Duplicate, Cannot Reproduce) не відтворяться.");
        }
    }
}

/// <summary>The transition that completes an issue.</summary>
internal sealed record DoneTransition(string Id, string Name, bool AcceptsResolution)
{
    /// <summary>Among the transitions into the category <c>done</c>, the one called "Done", else the first.</summary>
    public static DoneTransition? Pick(JsonElement answer)
    {
        var done = answer.Items("transitions")
            .Where(t => t.Text("id") is not null && t.Property("to")?.Property("statusCategory")?.Text("key") == "done")
            .ToList();
        if (done.Count == 0)
        {
            return null;
        }

        var named = done.Where(t => string.Equals(t.Property("to")?.Text("name"), "Done", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(t.Text("name"), "Done", StringComparison.OrdinalIgnoreCase)).ToList();
        var chosen = named.Count > 0 ? named[0] : done[0];
        return new DoneTransition(chosen.Text("id")!, chosen.Text("name") ?? "?", chosen.Property("fields")?.Property("resolution") is not null);
    }
}
