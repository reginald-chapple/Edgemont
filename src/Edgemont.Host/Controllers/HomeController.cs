using Edgemont.Planning.Native;
using Microsoft.AspNetCore.Mvc;

namespace Edgemont.Host.Controllers;

/// <summary>
/// Workspace Home controller rendering the primary Strategy overview shell and readiness endpoints.
/// </summary>
public sealed class HomeController : Controller
{
    private readonly IPlanningMathEngine _planningEngine;
    private readonly IWheelMathEngine _wheelEngine;

    /// <summary>
    /// Initializes a new instance of <see cref="HomeController"/>.
    /// </summary>
    /// <param name="planningEngine">Native planning engine facade.</param>
    /// <param name="wheelEngine">Native probability and odds engine facade.</param>
    public HomeController(IPlanningMathEngine planningEngine, IWheelMathEngine wheelEngine)
    {
        ArgumentNullException.ThrowIfNull(planningEngine);
        ArgumentNullException.ThrowIfNull(wheelEngine);
        _planningEngine = planningEngine;
        _wheelEngine = wheelEngine;
    }

    /// <summary>
    /// Renders the Workspace Home dashboard.
    /// </summary>
    /// <returns>Workspace Home Razor view.</returns>
    [HttpGet]
    public IActionResult Index() => View();

    /// <summary>
    /// Returns a lightweight plain-JSON health status verifying both native calculation engines are loaded.
    /// </summary>
    /// <returns>HTTP 200 JSON payload.</returns>
    [HttpGet("/health")]
    public IActionResult Health()
    {
        uint plannerAbi = _planningEngine.GetAbiVersion();
        (uint major, uint minor, uint patch, _) = _wheelEngine.GetAbiVersion();
        return Ok(new
        {
            status = "ready",
            engines = new
            {
                planningAbi = plannerAbi,
                forecastVersion = $"{major}.{minor}.{patch}",
            },
        });
    }
}
