using System.Security.Cryptography;
using System.Text;

namespace BcProxy.Middleware;

/// <summary>
/// Requires the X-API-Key header to match the configured "ApiKey" (set it as an environment variable
/// on the service; do not keep it in appsettings.json). Outside Development an empty key is a startup
/// error (see Program.cs), so this can never silently run open in production.
/// </summary>
public class ApiKeyMiddleware
{
    private readonly RequestDelegate _next;
    private const string API_KEY_HEADER = "X-API-Key";

    public ApiKeyMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, IConfiguration configuration)
    {
        var apiKey = configuration["ApiKey"];

        // Only reachable in Development; Program.cs refuses to start without a key anywhere else.
        if (string.IsNullOrEmpty(apiKey))
        {
            await _next(context);
            return;
        }

        if (!context.Request.Headers.TryGetValue(API_KEY_HEADER, out var provided) || !KeysMatch(provided.ToString(), apiKey))
        {
            context.Response.StatusCode = 401;
            await context.Response.WriteAsync("Unauthorized. Missing or invalid API key.");
            return;
        }

        await _next(context);
    }

    /// <summary>Constant-time comparison so response timing does not leak how much of a guess was right.</summary>
    internal static bool KeysMatch(string provided, string expected)
    {
        var a = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}
