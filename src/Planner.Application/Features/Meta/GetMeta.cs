using System.Reflection;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Application.Features.Auth;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Meta;

public sealed record CalibrationInfo(bool Enabled);

/// <summary>Wire format of <c>GET /meta</c> (contract C9).</summary>
public sealed record MetaDto(
    string Version,
    string Engine,
    CalibrationInfo Calibration,
    bool RegistrationEnabled,
    ForecastParameters ForecastParameterDefaults,
    IReadOnlyList<string> AvailableTextModes,
    IReadOnlyList<TrackerDescriptor> Trackers);

public sealed record GetMetaQuery : IQuery<MetaDto>;

public sealed class GetMetaHandler : IQueryHandler<GetMetaQuery, MetaDto>
{
    private readonly IOptions<AuthOptions> _auth;
    private readonly IOptions<ForecastingOptions> _forecasting;
    private readonly ITrackerCatalog _trackers;
    private readonly ITextConceptExtractor _concepts;

    public GetMetaHandler(
        IOptions<AuthOptions> auth,
        IOptions<ForecastingOptions> forecasting,
        ITrackerCatalog trackers,
        ITextConceptExtractor concepts)
    {
        _auth = auth;
        _forecasting = forecasting;
        _trackers = trackers;
        _concepts = concepts;
    }

    public Task<Result<MetaDto>> HandleAsync(GetMetaQuery query, CancellationToken ct)
        => Task.FromResult<Result<MetaDto>>(new MetaDto(
            ApplicationVersion(),
            _forecasting.Value.Engine,
            new CalibrationInfo(Enabled: false),
            _auth.Value.AllowRegistration,
            ForecastParameters.Default,
            _concepts.IsConfigured ? ["words", "claude"] : ["words"],
            _trackers.List()));

    /// <summary>The product version from the build (<c>&lt;Version&gt;</c> in Directory.Build.props), without build metadata.</summary>
    private static string ApplicationVersion()
    {
        var informational = typeof(GetMetaHandler).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        return informational?.Split('+')[0] ?? "0.0.0";
    }
}
