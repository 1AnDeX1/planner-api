using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Domain.Auditing;

namespace Planner.Application.Features.TrackerLinks;

// "Which tracker account is me" (plan 10, 10.4). The account is confirmed by the user themself and is the only bridge between a
// person of the tracker and a user of Planner. Nobody is ever shown an account id after it has been linked: only whether it is.

/// <summary>Error codes of the tracker links (docs/error-codes.md).</summary>
public static class TrackerLinkErrors
{
    /// <summary>The tracker account is already confirmed by another user.</summary>
    public const string AccountTakenCode = "tracker_link.account_taken";
}

/// <summary>Whether the user has confirmed a tracker account. Never the account itself.</summary>
public sealed record TrackerLinkDto(bool Linked);

/// <summary>A person of the tracker the user may pick as themself. Shown once, never stored or logged.</summary>
public sealed record TrackerPersonCandidateDto(string ExternalAccountId, string DisplayName);

/// <summary>A member of the project that has confirmed a tracker account (without the account).</summary>
public sealed record TrackerLinkMemberDto(Guid UserId, string DisplayName);

// ---- Searching the people of the tracker

public sealed record SearchTrackerPersonsQuery(Guid ProjectId, string? Q) : IQuery<IReadOnlyList<TrackerPersonCandidateDto>>;

public sealed class SearchTrackerPersonsValidator : AbstractValidator<SearchTrackerPersonsQuery>
{
    public const int MinQueryLength = 2;
    public const int MaxQueryLength = 100;

    public SearchTrackerPersonsValidator()
    {
        RuleFor(x => x.Q)
            .Cascade(CascadeMode.Stop)
            .Must(q => !string.IsNullOrWhiteSpace(q)).WithErrorCode("required")
            .Must(q => q!.Trim().Length >= MinQueryLength).WithErrorCode("too_short")
            .Must(q => q!.Trim().Length <= MaxQueryLength).WithErrorCode("too_long");
    }
}

/// <summary>
/// Asks the tracker, with the credentials of the project's connection, for the people whose name matches. Bots are left out. The names are
/// passed through and forgotten: the use case keeps none of them and logs none (the logging decorators never print content).
/// </summary>
public sealed class SearchTrackerPersonsHandler(
    IProjectAccess access,
    ProjectTrackerResolver tracker) : IQueryHandler<SearchTrackerPersonsQuery, IReadOnlyList<TrackerPersonCandidateDto>>
{
    public const int MaxCandidates = 20;

    public async Task<Result<IReadOnlyList<TrackerPersonCandidateDto>>> HandleAsync(SearchTrackerPersonsQuery query, CancellationToken ct)
    {
        var member = await access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var resolved = await tracker.ResolveAsync(query.ProjectId, ct);
        if (resolved.IsFailure)
        {
            return resolved.Error!;
        }

        var found = await resolved.Value.Adapter.FindPersonsAsync(resolved.Value.Connection, query.Q!.Trim(), ct);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        IReadOnlyList<TrackerPersonCandidateDto> candidates =
        [
            .. found.Value
                .Where(hit => !hit.IsBot)
                .Take(MaxCandidates)
                .Select(hit => new TrackerPersonCandidateDto(hit.ExternalAccountId, hit.DisplayName)),
        ];
        return Result.Success(candidates);
    }
}

// ---- The user's own link

public sealed record GetTrackerLinkQuery(Guid ProjectId) : IQuery<TrackerLinkDto>;

public sealed class GetTrackerLinkHandler(
    IProjectAccess access,
    IProjectQueries projects,
    ICurrentUser currentUser,
    ITrackerLinkQueries links) : IQueryHandler<GetTrackerLinkQuery, TrackerLinkDto>
{
    public async Task<Result<TrackerLinkDto>> HandleAsync(GetTrackerLinkQuery query, CancellationToken ct)
    {
        var member = await access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var project = await projects.GetDetailsAsync(query.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        return new TrackerLinkDto(await links.HasLinkAsync(project.ConnectionId, currentUser.RequireUserId(), ct));
    }
}

public sealed record PutTrackerLinkCommand(Guid ProjectId, string? ExternalAccountId) : ICommand<TrackerLinkDto>;

public sealed class PutTrackerLinkValidator : AbstractValidator<PutTrackerLinkCommand>
{
    public const int MaxAccountIdLength = 200;

    public PutTrackerLinkValidator()
    {
        RuleFor(x => x.ExternalAccountId)
            .Cascade(CascadeMode.Stop)
            .Must(id => !string.IsNullOrWhiteSpace(id)).WithErrorCode("required")
            .Must(id => id!.Trim().Length <= MaxAccountIdLength).WithErrorCode("too_long");
    }
}

/// <summary>
/// The user says "this account is me". The account becomes theirs unless somebody else has it (the first to claim wins); an earlier
/// account of the same user on this connection is let go in the same transaction. The same account again changes nothing. A bot cannot
/// be claimed. The audit record names the project only.
/// </summary>
/// <remarks>
/// No check can tell that the user really is that person: this is a known, accepted risk (docs/privacy.md, ADR 0011). The account is
/// created in Planner's list of people if the import has not met it yet; whether it is a bot is known from the imports.
/// </remarks>
public sealed class PutTrackerLinkHandler(
    IProjectAccess access,
    IProjectQueries projects,
    ICurrentUser currentUser,
    ITrackerPersonRepository people,
    IUnitOfWork unitOfWork,
    IAuditLog audit,
    TimeProvider timeProvider) : ICommandHandler<PutTrackerLinkCommand, TrackerLinkDto>
{
    public async Task<Result<TrackerLinkDto>> HandleAsync(PutTrackerLinkCommand command, CancellationToken ct)
    {
        var member = await access.RequireMemberAsync(command.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var project = await projects.GetDetailsAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        var userId = currentUser.RequireUserId();
        var accountId = command.ExternalAccountId!.Trim();

        var found = await people.GetOrCreateAsync(project.ConnectionId, [accountId], [], timeProvider.GetUtcNow(), ct);
        var person = found[accountId];

        if (person.IsBot)
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["externalAccountId"] = ["bot_account"] });
        }

        if (person.LinkedUserId == userId)
        {
            return new TrackerLinkDto(true);
        }

        if (person.LinkedUserId is not null)
        {
            return Error.Conflict(TrackerLinkErrors.AccountTakenCode);
        }

        // One account per user and connection (a unique index): the old one is let go, and that is written before the new one is taken.
        if (await people.GetLinkedAsync(project.ConnectionId, userId, ct) is { } previous)
        {
            previous.Unlink();
            await unitOfWork.FlushAsync(ct);
        }

        person.LinkTo(userId);
        audit.Record(new AuditRecord(
            AuditActions.TrackerLinkConfirmed,
            command.ProjectId,
            "tracker_link",
            userId.ToString(),
            new Dictionary<string, object?> { ["projectId"] = command.ProjectId }));

        return new TrackerLinkDto(true);
    }
}

public sealed record DeleteTrackerLinkCommand(Guid ProjectId) : ICommand<Unit>;

/// <summary>The user lets their own account go. Nothing to let go is not an error.</summary>
public sealed class DeleteTrackerLinkHandler(
    IProjectAccess access,
    IProjectQueries projects,
    ICurrentUser currentUser,
    ITrackerPersonRepository people,
    IAuditLog audit) : ICommandHandler<DeleteTrackerLinkCommand, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DeleteTrackerLinkCommand command, CancellationToken ct)
    {
        var member = await access.RequireMemberAsync(command.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var project = await projects.GetDetailsAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        var userId = currentUser.RequireUserId();
        if (await people.GetLinkedAsync(project.ConnectionId, userId, ct) is { } person)
        {
            person.Unlink();
            audit.Record(new AuditRecord(
                AuditActions.TrackerLinkRemoved,
                command.ProjectId,
                "tracker_link",
                userId.ToString(),
                new Dictionary<string, object?> { ["projectId"] = command.ProjectId }));
        }

        return Unit.Value;
    }
}

// ---- The team lead's view and the revoking of a link

public sealed record ListProjectTrackerLinksQuery(Guid ProjectId) : IQuery<IReadOnlyList<TrackerLinkMemberDto>>;

/// <summary>Which members have confirmed an account: names of members only, never an account (team lead).</summary>
public sealed class ListProjectTrackerLinksHandler(
    IProjectAccess access,
    ITrackerLinkQueries links,
    IIdentityService identity) : IQueryHandler<ListProjectTrackerLinksQuery, IReadOnlyList<TrackerLinkMemberDto>>
{
    public async Task<Result<IReadOnlyList<TrackerLinkMemberDto>>> HandleAsync(ListProjectTrackerLinksQuery query, CancellationToken ct)
    {
        var teamLead = await access.RequireTeamLeadAsync(query.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var userIds = await links.ListLinkedMemberIdsAsync(query.ProjectId, ct);
        var users = await identity.ListByIdsAsync([.. userIds], ct);

        IReadOnlyList<TrackerLinkMemberDto> items =
        [
            .. users
                .OrderBy(user => user.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(user => user.DisplayName, StringComparer.Ordinal)
                .ThenBy(user => user.Id)
                .Select(user => new TrackerLinkMemberDto(user.Id, user.DisplayName)),
        ];
        return Result.Success(items);
    }
}

public sealed record RevokeTrackerLinkCommand(Guid ProjectId, Guid UserId) : ICommand<Unit>;

/// <summary>
/// A team lead takes away the link of a member (the remedy against somebody else's account claimed by mistake or on purpose). Only the
/// members of this project can be touched, and a member without a link is not an error.
/// </summary>
public sealed class RevokeTrackerLinkHandler(
    IProjectAccess access,
    IProjectQueries projects,
    ITrackerLinkQueries links,
    ITrackerPersonRepository people,
    IAuditLog audit) : ICommandHandler<RevokeTrackerLinkCommand, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RevokeTrackerLinkCommand command, CancellationToken ct)
    {
        var teamLead = await access.RequireTeamLeadAsync(command.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var project = await projects.GetDetailsAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        // The connection may serve other projects: only the members of this one can be touched from here.
        var linkedMembers = await links.ListLinkedMemberIdsAsync(command.ProjectId, ct);
        if (!linkedMembers.Contains(command.UserId))
        {
            return Unit.Value;
        }

        if (await people.GetLinkedAsync(project.ConnectionId, command.UserId, ct) is { } person)
        {
            person.Unlink();
            audit.Record(new AuditRecord(
                AuditActions.TrackerLinkRemoved,
                command.ProjectId,
                "tracker_link",
                command.UserId.ToString(),
                new Dictionary<string, object?> { ["byTeamLead"] = true }));
        }

        return Unit.Value;
    }
}
