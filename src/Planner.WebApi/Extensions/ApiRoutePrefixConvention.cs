using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Routing;

namespace Planner.WebApi.Extensions;

/// <summary>Prepends a fixed prefix (<c>api/v1</c>) to the route of every controller, so versioning stays in one place.</summary>
public sealed class ApiRoutePrefixConvention : IApplicationModelConvention
{
    public const string V1 = "api/v1";

    public ApiRoutePrefixConvention(string prefix)
    {
        _prefix = new(new RouteAttribute(prefix));
    }

    private readonly AttributeRouteModel _prefix;

    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers)
        {
            var routed = controller.Selectors.Where(s => s.AttributeRouteModel is not null).ToArray();
            foreach (var selector in routed)
            {
                selector.AttributeRouteModel = AttributeRouteModel.CombineAttributeRouteModel(_prefix, selector.AttributeRouteModel);
            }

            // Controllers that only route per action: prefix the controller selector so action routes inherit it.
            if (routed.Length == 0)
            {
                foreach (var selector in controller.Selectors)
                {
                    selector.AttributeRouteModel = _prefix;
                }
            }
        }
    }
}
