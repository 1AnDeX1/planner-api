namespace Planner.Infrastructure.Persistence.Seed;

/// <summary>Configuration section <c>Seed</c>: the demo accounts and projects (plans/00-architecture.md, section 5).</summary>
public sealed class DemoSeedOptions
{
    public const string SectionName = "Seed";

    public bool Demo { get; set; }

    public string LeadEmail { get; set; } = "lead@demo.local";

    public string DevEmail { get; set; } = "dev@demo.local";

    /// <summary>The password of both demo accounts. Comes from configuration only (environment or user secrets); there is no default.</summary>
    public string? Password { get; set; }

    /// <summary>Plan 12: also fill <c>DEMO</c> with forecasts of several authors that have an actual time (needs <see cref="Demo"/> to have run once). Off by default.</summary>
    public bool DemoFeedback { get; set; }

    /// <summary>Plan 12: delete the forecasts the feedback seed made before making them again (the ids change, the numbers do not). Does nothing without <see cref="DemoFeedback"/>.</summary>
    public bool DemoFeedbackReset { get; set; }

    /// <summary>Plan 12: also confirm a tracker account (<c>acc-N</c>) for each author, so that "my estimates" has data. Does nothing without <see cref="DemoFeedback"/>.</summary>
    public bool DemoFeedbackLinkAccounts { get; set; }
}
