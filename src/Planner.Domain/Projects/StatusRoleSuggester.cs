using System.Text.RegularExpressions;

namespace Planner.Domain.Projects;

/// <summary>
/// Suggests how a tracker status counts towards active time. Only a suggestion: the stored role stays
/// <see cref="RoleSource.Auto"/> until a team lead confirms it.
/// </summary>
public static class StatusRoleSuggester
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);

    // The word boundary is on the left only, so "Waiting", "Reviewed" and "Testing" match, but "Latest" and "Contest" do not.
    private static readonly Regex EnglishWaiting = new(@"\b(block|wait|hold|pending|review|qa|test)", Options, MatchTimeout);

    // An optional "за" prefix covers "Заблоковано"; "Розблоковано" (unblocked) still does not match, as "блок" is not at a word start.
    private static readonly Regex UkrainianWaiting = new(@"\b(за)?(очіку|блок|ревʼю|рев'ю|ревью|тест)", Options, MatchTimeout);

    public static StatusRole Suggest(TrackerCategory category, string name)
    {
        if (category != TrackerCategory.InProgress)
        {
            return StatusRole.NotCounted;
        }

        return IsWaiting(name ?? string.Empty) ? StatusRole.Waiting : StatusRole.InWork;
    }

    private static bool IsWaiting(string name)
    {
        try
        {
            return EnglishWaiting.IsMatch(name) || UkrainianWaiting.IsMatch(name);
        }
        catch (RegexMatchTimeoutException)
        {
            // A pathological name is not worth failing the import for; the team lead confirms the role anyway.
            return false;
        }
    }
}
