using Planner.Application.Common;
using Planner.Domain.Integrations;

namespace Planner.Application.Abstractions.Trackers;

/// <summary>
/// The only way Planner writes to a tracker (plan 15, ADR 0016): it creates one issue. Separate from <see cref="ITrackerAdapter"/>, which
/// stays read only, so that code that reads cannot write by accident. An adapter whose <see cref="TrackerCapabilities.CanCreateIssues"/>
/// is true has a creator for its type. Expected failures are <c>tracker.*</c> errors, never exceptions; creators must not log secrets,
/// texts of issues or messages of the tracker.
/// </summary>
public interface ITrackerIssueCreator
{
    TrackerType Type { get; }

    /// <summary>
    /// Creates the issue in the project, in the name of the owner of the credentials.
    /// <para><paramref name="ct"/> cancels only what happens <b>before</b> the issue is sent (reading the issue types and components). Once
    /// the request that creates the issue has left, it is not cancelled (a client that went away must not leave an issue nobody knows about);
    /// the creator bounds it with a time limit of its own and never repeats it. After <c>tracker.unavailable</c> or
    /// <c>tracker.bad_response</c> of that request the issue <b>may exist</b>: the user has to look in the tracker before trying again.
    /// <c>tracker.request_not_sent</c> means the request never left: nothing was created. Those two codes are therefore never used for a
    /// failure before the sending: such a failure is <c>tracker.request_not_sent</c> (<see cref="TrackerErrors.BeforeSending"/>).</para>
    /// </summary>
    Task<Result<CreatedIssue>> CreateIssueAsync(ConnectionInfo connection, CreateIssueRequest request, CancellationToken ct);
}

public interface ITrackerIssueCreatorFactory
{
    ITrackerIssueCreator? Get(TrackerType type);
}

/// <summary>What to create. The texts are the user's own; none of them is ever logged.</summary>
/// <param name="Summary">One line, at most 255 characters.</param>
/// <param name="Description">Plain text, paragraphs separated by blank lines; null for none.</param>
/// <param name="IssueTypeName">Matched against the types of the project without regard to case.</param>
/// <param name="Components">Names, matched without regard to case; the ones the project does not have are left out.</param>
/// <param name="Labels">Whitespace in a label becomes <c>_</c> (<see cref="TrackerLabels"/>).</param>
/// <param name="OriginalEstimateMinutes">Above zero, or null when no estimate is to be written.</param>
public sealed record CreateIssueRequest(
    string ProjectKey,
    string Summary,
    string? Description,
    string IssueTypeName,
    IReadOnlyList<string> Components,
    IReadOnlyList<string> Labels,
    int? OriginalEstimateMinutes)
{
    // The texts of an issue stay out of every log line that prints the request.
    public override string ToString() => $"{nameof(CreateIssueRequest)} {{ ProjectKey = {ProjectKey} }}";
}

/// <param name="Url">The address of the issue in the tracker; null when there is none to show (the demo tracker).</param>
/// <param name="SkippedComponents">The requested components the project does not have, as they were requested.</param>
/// <param name="SanitizedLabels">The labels that had to be changed, as they were sent.</param>
/// <param name="EstimateSkipped">True when an estimate was requested and the tracker did not accept it (the issue was created without).</param>
public sealed record CreatedIssue(
    string Key,
    Uri? Url,
    IReadOnlyList<string> SkippedComponents,
    IReadOnlyList<string> SanitizedLabels,
    bool EstimateSkipped);

/// <summary>The labels of the trackers cannot contain whitespace: the one rule all creators apply.</summary>
public static class TrackerLabels
{
    /// <summary>
    /// The labels to send (blanks dropped, every whitespace character replaced by <c>_</c>, no duplicates, the order kept) and those of
    /// them that differ from what was asked for.
    /// </summary>
    public static (IReadOnlyList<string> Labels, IReadOnlyList<string> Changed) Sanitize(IEnumerable<string> labels)
    {
        ArgumentNullException.ThrowIfNull(labels);

        var result = new List<string>();
        var changed = new List<string>();
        var known = new HashSet<string>(StringComparer.Ordinal);

        foreach (var label in labels)
        {
            var trimmed = label?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            var clean = string.Create(trimmed.Length, trimmed, static (target, source) =>
            {
                for (var i = 0; i < source.Length; i++)
                {
                    target[i] = char.IsWhiteSpace(source[i]) ? '_' : source[i];
                }
            });

            if (!known.Add(clean))
            {
                continue;
            }

            result.Add(clean);
            if (!string.Equals(clean, label, StringComparison.Ordinal))
            {
                changed.Add(clean);
            }
        }

        return (result, changed);
    }
}
