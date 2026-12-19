using BcProxy.Services;
using Microsoft.AspNetCore.Mvc;

namespace BcProxy.Controllers;

/// <summary>The error handling every Business Central endpoint needs, in one place.</summary>
public abstract class BcControllerBase : ControllerBase
{
    protected abstract ILogger Logger { get; }

    protected async Task<ActionResult> Run(string what, Func<Task<ActionResult>> work)
    {
        try
        {
            Logger.LogInformation("GET {Operation}", what);
            return await work();
        }
        catch (BusinessCentralException ex)
        {
            Logger.LogError(ex, "BC error during {Operation}", what);
            return ex.StatusCode.HasValue
                ? StatusCode((int)ex.StatusCode.Value, new { error = "Business Central Error", message = ex.Message })
                : StatusCode(502, new { error = "Bad Gateway", message = "Failed to reach Business Central" });
        }
        catch (HttpRequestException ex)
        {
            Logger.LogError(ex, "HTTP error during {Operation}", what);
            return StatusCode(502, new { error = "Bad Gateway", message = "Failed to reach Business Central" });
        }
        catch (TaskCanceledException)
        {
            Logger.LogError("Timeout during {Operation}", what);
            return StatusCode(504, new { error = "Gateway Timeout", message = "Request to Business Central timed out" });
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unexpected error during {Operation}", what);
            return StatusCode(500, new { error = "Internal Server Error", message = "An unexpected error occurred" });
        }
    }
}
