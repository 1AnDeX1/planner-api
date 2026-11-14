using System.Globalization;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Sync;
using Planner.Domain.Auditing;
using Planner.Domain.Common;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Projects;

public sealed record WorkHoursInput(string? From, string? To);

/// <summary>Replaces the working calendar. Times are <c>HH:mm</c>, holidays <c>yyyy-MM-dd</c>; every rule is the domain's (<see cref="WorkCalendar.TryCreate"/>).</summary>
public sealed record UpdateCalendarCommand(
    Guid ProjectId,
    string? TimeZone,
    IReadOnlyList<int>? WorkDays,
    IReadOnlyList<WorkHoursInput>? WorkHours,
    IReadOnlyList<string>? Holidays) : ICommand<ProjectDto>;

public sealed class UpdateCalendarHandler(
    IProjectAccess access,
    IProjectRepository projects,
    ITrackerConnectionRepository connections,
    IAuditLog audit,
    IUnitOfWork unitOfWork,
    IRecomputeRequester recompute,
    ProjectDtoFactory dtos,
    TimeProvider timeProvider) : ICommandHandler<UpdateCalendarCommand, ProjectDto>
{
    public async Task<Result<ProjectDto>> HandleAsync(UpdateCalendarCommand command, CancellationToken ct)
    {
        var teamLead = await access.RequireTeamLeadAsync(command.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var project = await projects.GetAsync(command.ProjectId, ct);
        var connection = project is null ? null : await connections.GetAsync(project.ConnectionId, ct);
        if (project is null || connection is null)
        {
            return Error.NotFound(ProjectErrors.NotFoundCode);
        }

        var violations = new List<Violation>();
        var hours = ParseHours(command.WorkHours, violations);
        var holidays = ParseHolidays(command.Holidays, violations);

        WorkCalendar? calendar = null;
        if (violations.Count == 0
            && !WorkCalendar.TryCreate(command.TimeZone, command.WorkDays, hours, holidays, out calendar, out var invalid))
        {
            violations.AddRange(invalid);
        }

        if (violations.Count > 0)
        {
            var fields = violations
                .GroupBy(violation => violation.Field)
                .ToDictionary(group => group.Key, group => group.Select(violation => violation.Code).Distinct().ToArray());
            return Error.Validation("validation.failed", fields);
        }

        var before = WorkCalendarDto.From(project.WorkCalendar);
        if (project.ChangeWorkCalendar(calendar!, timeProvider.GetUtcNow()))
        {
            audit.Record(new AuditRecord(
                AuditActions.CalendarChanged,
                project.Id,
                "project",
                project.Id.ToString(),
                new Dictionary<string, object?> { ["before"] = before, ["after"] = WorkCalendarDto.From(project.WorkCalendar) }));

            // Working minutes depend on the calendar: recompute the stored issues once the change is committed.
            unitOfWork.OnCommitted(token => recompute.RequestAsync(project.Id, token));
        }

        return await dtos.CreateAsync(project, connection.Type, ct);
    }

    private static List<WorkInterval>? ParseHours(IReadOnlyList<WorkHoursInput>? input, List<Violation> violations)
    {
        if (input is null)
        {
            return null;
        }

        var parsed = new List<WorkInterval>(input.Count);
        foreach (var item in input)
        {
            if (item is not null
                && TimeOnly.TryParseExact(item.From, WorkCalendarDto.TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)
                && TimeOnly.TryParseExact(item.To, WorkCalendarDto.TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var to))
            {
                parsed.Add(new WorkInterval(from, to));
            }
            else
            {
                violations.Add(new Violation("workHours", "invalid_work_hours"));
            }
        }

        return parsed;
    }

    private static List<DateOnly>? ParseHolidays(IReadOnlyList<string>? input, List<Violation> violations)
    {
        if (input is null)
        {
            return null;
        }

        var parsed = new List<DateOnly>(input.Count);
        foreach (var item in input)
        {
            if (DateOnly.TryParseExact(item, WorkCalendarDto.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                parsed.Add(date);
            }
            else
            {
                violations.Add(new Violation("holidays", "invalid_holiday"));
            }
        }

        return parsed;
    }
}
