using System.Globalization;
using System.Text;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;

namespace Planner.Application.Features.Forecasts;

/// <summary>What the column "result" of "my forecasts" says about a row: the same states the front end shows.</summary>
public enum ForecastResultKind
{
    /// <summary>A refusal: there is no range to compare with.</summary>
    NoForecast,

    Unlinked,

    /// <summary>Linked to an issue that gives no actual time.</summary>
    NoFact,

    /// <summary>Linked, the actual time is not known yet.</summary>
    Pending,

    Below,
    Within,
    Above,
}

/// <summary>
/// The forecasts as a file for a spreadsheet: UTF-8 with a byte order mark, <c>;</c> between the cells, CRLF between the rows, whole
/// numbers only. A text that a spreadsheet would take for a formula gets an apostrophe in front (CSV injection). The file is read by a
/// person, so its headers and words are Ukrainian.
/// </summary>
public static class ForecastCsv
{
    private const char Separator = ';';

    private const string NewRow = "\r\n";

    /// <summary>The first characters that start a formula, and the control characters that can hide one.</summary>
    private const string FormulaStarts = "=+-@\t\r\n";

    public static IReadOnlyList<string> Headers { get; } =
    [
        "Дата (UTC)", "Заголовок", "Тип", "Ключ задачі", "P15, хв", "P50, хв", "P85, хв", "Моя оцінка, хв", "Факт, хв", "Результат",
        "Причина відмови",
    ];

    public static byte[] Write(IEnumerable<ForecastExportRow> rows)
    {
        var text = new StringBuilder();
        AppendRow(text, Headers);
        foreach (var row in rows)
        {
            AppendRow(text,
            [
                row.CreatedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                Cell(row.Title),
                Cell(row.IssueType),
                Cell(row.LinkedExternalKey),
                Number(row.P15Minutes),
                Number(row.P50Minutes),
                Number(row.P85Minutes),
                Number(row.UserEstimateMinutes),
                Number(row.ActualEffortMinutes),
                Cell(Describe(ResultOf(row))),
                Cell(row.AbstainReason is { } reason ? Describe(reason) : null),
            ]);
        }

        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        return [.. encoding.GetPreamble(), .. encoding.GetBytes(text.ToString())];
    }

    public static ForecastResultKind ResultOf(ForecastExportRow row)
    {
        if (row.Status != ForecastStatus.Ok)
        {
            return ForecastResultKind.NoForecast;
        }

        if (row.LinkedExternalKey is null)
        {
            return ForecastResultKind.Unlinked;
        }

        if (row.ActualStatus == ActualStatus.Unavailable)
        {
            return ForecastResultKind.NoFact;
        }

        return row.ActualEffortMinutes switch
        {
            null => ForecastResultKind.Pending,
            { } actual when actual < row.P15Minutes => ForecastResultKind.Below,
            { } actual when actual > row.P85Minutes => ForecastResultKind.Above,
            _ => ForecastResultKind.Within,
        };
    }

    /// <summary>A text as a cell: protected against being read as a formula, and quoted when it holds a separator, a quote or a line break.</summary>
    public static string Cell(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var safe = FormulaStarts.Contains(text[0]) ? "'" + text : text;
        return safe.AsSpan().IndexOfAny(";\"\r\n") < 0 ? safe : "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string Number(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static void AppendRow(StringBuilder text, IEnumerable<string> cells) => text.AppendJoin(Separator, cells).Append(NewRow);

    private static string Describe(ForecastResultKind kind) => kind switch
    {
        ForecastResultKind.NoForecast => "Прогноз не побудовано",
        ForecastResultKind.Unlinked => "Без факту",
        ForecastResultKind.NoFact => "Факту не буде",
        ForecastResultKind.Pending => "Очікуємо завершення",
        ForecastResultKind.Below => "Нижче діапазону",
        ForecastResultKind.Within => "У межах діапазону",
        _ => "Вище діапазону",
    };

    private static string Describe(AbstainReason reason) => reason switch
    {
        AbstainReason.NoHistory => "У проєкті немає придатних завершених задач цього типу.",
        AbstainReason.NoSimilar => "Немає достатньо схожих задач: опис не схожий на жодну групу завершених задач.",
        AbstainReason.TooFewIssues => "Замало схожих задач для надійного прогнозу.",
        _ => "Схожі задачі дуже різні за тривалістю, тому діапазон був би надто широким.",
    };
}
