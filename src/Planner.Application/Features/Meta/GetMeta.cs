using System.Reflection;
using Microsoft.Extensions.Options;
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
    IReadOnlyList<TrackerDescriptor> Trackers);

public sealed record GetMetaQuery : IQuery<MetaDto>;

public sealed class GetMetaHandler(
    IOptions<AuthOptions> auth,
    IOptions<ForecastingOptions> forecasting,
    ITrackerCatalog trackers) : IQueryHandler<GetMetaQuery, MetaDto>
{
    public Task<Result<MetaDto>> HandleAsync(GetMetaQuery query, CancellationToken ct)
        => Task.FromResult<Result<MetaDto>>(new MetaDto(
            ApplicationVersion(),
            forecasting.Value.Engine,
            new CalibrationInfo(Enabled: false),
            auth.Value.AllowRegistration,
            ForecastParameters.Default,
            trackers.List()));

    /// <summary>The product version from the build (<c>&lt;Version&gt;</c> in Directory.Build.props), without build metadata.</summary>
    private static string ApplicationVersion()
    {
        var informational = typeof(GetMetaHandler).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        return informational?.Split('+')[0] ?? "0.0.0";
    }
}
