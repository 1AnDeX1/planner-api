namespace Planner.Infrastructure.Trackers.Fake.Data;

public enum IssueKind
{
    Bug,
    Story,
    Task,
}

/// <summary>One subject area of the demo projects: its component name, labels and the words its issues are written with.</summary>
public sealed record Theme(
    string Name,
    IReadOnlyList<string> Labels,
    IReadOnlyList<string> EnglishTerms,
    IReadOnlyList<string> UkrainianTerms);

/// <summary>
/// The texts of the generated issues. The similarity of plan 07 needs a real signal in them, and the data has to be able to prove it:
/// <list type="bullet">
/// <item>every summary holds the first two terms of its theme and language (the "anchors") and one more term of the theme, so that two
/// issues of one theme and language always share at least two tokens;</item>
/// <item>the terms of all themes and both languages are pairwise different, and every summary template has exactly one other
/// content word (a verb; the rest of the template is stop words), so that issues of different themes share at most that one word.</item>
/// </list>
/// A change of any list or template changes the generated dataset (see docs/fake-dataset.md).
/// </summary>
public static class Themes
{
    public static IReadOnlyList<Theme> All { get; } =
    [
        new("auth", ["security", "login", "sso"],
            ["login", "password", "session", "token", "oauth", "credentials", "logout", "passkey"],
            ["логін", "пароль", "сесія", "токен", "авторизація", "автентифікація", "вхід", "реєстрація"]),
        new("export", ["export", "files", "backup"],
            ["export", "download", "csv", "xlsx", "archive", "dump", "bundle", "zip"],
            ["експорт", "вивантаження", "архів", "дамп", "стиснення", "формат", "кодування", "розширення"]),
        new("search", ["search", "index", "ux"],
            ["search", "query", "index", "filter", "ranking", "autocomplete", "suggest", "facet"],
            ["пошук", "запит", "індекс", "фільтр", "ранжування", "підказки", "релевантність", "фасет"]),
        new("billing", ["billing", "payments", "invoices"],
            ["billing", "invoice", "payment", "subscription", "refund", "tax", "checkout", "coupon"],
            ["білінг", "рахунок", "оплата", "підписка", "повернення", "податок", "оформлення", "купон"]),
        new("notifications", ["notifications", "email", "push"],
            ["notification", "email", "push", "alert", "reminder", "digest", "unsubscribe", "banner"],
            ["сповіщення", "пошта", "пуш", "оповіщення", "нагадування", "дайджест", "розсилка", "банер"]),
        new("dashboard", ["dashboard", "widgets", "charts"],
            ["dashboard", "widget", "chart", "layout", "tile", "metrics", "panel", "drilldown"],
            ["дашборд", "віджет", "діаграма", "макет", "плитка", "метрики", "панель", "деталізація"]),
        new("import", ["import", "migration", "data"],
            ["import", "upload", "parser", "migration", "mapping", "validation", "bulk", "spreadsheet"],
            ["імпорт", "завантаження", "парсер", "міграція", "мапінг", "валідація", "пакетний", "таблиця"]),
        new("permissions", ["permissions", "roles", "security"],
            ["permission", "role", "access", "policy", "admin", "grant", "ownership", "privilege"],
            ["дозвіл", "роль", "доступ", "політика", "адміністратор", "надання", "власник", "привілей"]),
        new("performance", ["performance", "slow", "optimization"],
            ["performance", "latency", "cache", "slow", "memory", "throughput", "timeout", "profiling"],
            ["продуктивність", "затримка", "кеш", "повільно", "ресурси", "навантаження", "таймаут", "профілювання"]),
        new("mobile", ["mobile", "ios", "android"],
            ["mobile", "android", "ios", "tablet", "gesture", "offline", "responsive", "touch"],
            ["мобільний", "андроїд", "айос", "планшет", "жест", "офлайн", "адаптивний", "дотик"]),
        new("api", ["api", "backend", "integration"],
            ["api", "endpoint", "rest", "payload", "pagination", "rate", "swagger", "schema"],
            ["апі", "ендпоінт", "рест", "пейлоад", "пагінація", "ліміт", "свагер", "схема"]),
        new("reports", ["reports", "analytics", "finance"],
            ["report", "pdf", "aggregate", "quarterly", "template", "statistics", "breakdown", "timesheet"],
            ["звіт", "агрегат", "квартальний", "статистика", "розбивка", "табель", "зведення", "шаблон"]),
    ];

    private static readonly string[][] EnglishSummaries =
    [
        // Bug
        ["Fix {a} {b} for {x}", "{a} {b} crashes on {x}", "Broken {a} {b} in {x}"],

        // Story
        ["Implement {a} {b} for {x}", "Support {a} {b} in {x}", "Introduce {a} {b} to {x}"],

        // Task
        ["Refactor {a} {b} for {x}", "Update {a} {b} in {x}", "Migrate {a} {b} to {x}"],
    ];

    private static readonly string[][] UkrainianSummaries =
    [
        ["Виправити {a} {b} для {x}", "Збій {a} {b} у {x}", "Не працює {a} {b} для {x}"],
        ["Реалізувати {a} {b} для {x}", "Додати {a} {b} у {x}", "Підтримка {a} {b} для {x}"],
        ["Оновити {a} {b} для {x}", "Рефакторинг {a} {b} у {x}", "Налаштувати {a} {b} для {x}"],
    ];

    private static readonly string[] EnglishDescriptions =
    [
        "The {a} flow is affected, together with {b}.",
        "Users report a problem with {a} and {b}.",
        "Needs a look at {a}, {b} and {x}.",
        "Seen after the last change of {a} in {x}.",
    ];

    private static readonly string[] UkrainianDescriptions =
    [
        "Це стосується {a} та {b}.",
        "Користувачі повідомляють про проблему з {a} і {x}.",
        "Потрібно перевірити {a}, {b} та {x}.",
        "Помічено після останньої зміни {a} у {x}.",
    ];

    /// <summary>The three summary templates of a kind of issue in a language. Placeholders: <c>{a}</c>, <c>{b}</c> (the anchors) and <c>{x}</c>.</summary>
    public static IReadOnlyList<string> SummaryTemplates(IssueKind kind, bool ukrainian)
        => (ukrainian ? UkrainianSummaries : EnglishSummaries)[(int)kind];

    /// <summary>Sentence templates for the description; each has <c>{a}</c> and ends with a full stop and has no other.</summary>
    public static IReadOnlyList<string> DescriptionTemplates(bool ukrainian) => ukrainian ? UkrainianDescriptions : EnglishDescriptions;

    /// <summary>Fills a summary template and capitalizes its first letter.</summary>
    public static string FillSummary(string template, string a, string b, string x)
    {
        var text = Fill(template, a, b, x);
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    public static string FillDescription(string template, string a, string b, string x) => Fill(template, a, b, x);

    private static string Fill(string template, string a, string b, string x)
        => template.Replace("{a}", a, StringComparison.Ordinal).Replace("{b}", b, StringComparison.Ordinal).Replace("{x}", x, StringComparison.Ordinal);
}
