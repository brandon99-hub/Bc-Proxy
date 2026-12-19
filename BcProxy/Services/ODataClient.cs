using System.Text.Json;
using System.Text.Json.Serialization;

namespace BcProxy.Services;

/// <summary>
/// The one place that talks OData to Business Central: builds filters safely and reads EVERY page
/// of a result (BC returns one server-driven page at a time and points to the next with
/// @odata.nextLink; ignoring it silently drops rows).
/// </summary>
public class ODataClient
{
    // Safety stop so a misbehaving server cannot make us loop forever.
    private const int MaxPages = 500;

    private readonly HttpClient _http;
    private readonly ILogger _logger;
    private readonly JsonSerializerOptions _json;

    public ODataClient(HttpClient http, ILogger logger)
    {
        _http = http;
        _logger = logger;
        _json = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
    }

    /// <summary>Escapes a value for use inside an OData string literal: O'Brien -> O''Brien.</summary>
    public static string Quote(string? value) => (value ?? string.Empty).Replace("'", "''");

    /// <summary>Builds "Field eq 'value'" with the value escaped.</summary>
    public static string Eq(string field, string? value) => $"{field} eq '{Quote(value)}'";

    /// <summary>Joins filter conditions with "and", skipping empty ones.</summary>
    public static string And(params string?[] conditions) =>
        string.Join(" and ", conditions.Where(c => !string.IsNullOrWhiteSpace(c)));

    /// <summary>
    /// Entity URL with an (encoded) $filter and, when given, $select; the bare entity when there is neither.
    /// $select matters on BC pages that hold calculated fields (FlowFields such as Balance_LCY): BC works
    /// those out for every row unless the columns are chosen.
    /// </summary>
    public static string BuildUrl(string entity, string? filter, IEnumerable<string>? select = null)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(filter)) parts.Add($"$filter={Uri.EscapeDataString(filter)}");
        var columns = select?.Where(c => !string.IsNullOrWhiteSpace(c)).ToArray() ?? Array.Empty<string>();
        if (columns.Length > 0) parts.Add($"$select={string.Join(",", columns.Select(Uri.EscapeDataString))}");
        return parts.Count == 0 ? entity : $"{entity}?{string.Join("&", parts)}";
    }

    public async Task<List<T>> GetAllAsync<T>(
        string entity,
        string? filter,
        CancellationToken cancellationToken,
        IEnumerable<string>? select = null,
        int? maxPageSize = null)
    {
        var results = new List<T>();
        string? url = BuildUrl(entity, filter, select);
        var pages = 0;

        while (!string.IsNullOrEmpty(url))
        {
            if (++pages > MaxPages)
            {
                throw new BusinessCentralException(
                    $"Business Central returned more than {MaxPages} pages for {entity}; stopping.", null);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            // Ask BC for small pages so no single request has to compute thousands of rows.
            if (maxPageSize.HasValue) request.Headers.TryAddWithoutValidation("Prefer", $"odata.maxpagesize={maxPageSize.Value}");
            var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError("Business Central returned {StatusCode}: {Error}", response.StatusCode, error);
                throw new BusinessCentralException(
                    $"Business Central API returned {response.StatusCode}: {error}", response.StatusCode);
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var page = JsonSerializer.Deserialize<ODataPage<T>>(body, _json);
            if (page?.Value != null) results.AddRange(page.Value);
            url = page?.NextLink;
        }

        if (pages > 1) _logger.LogDebug("Read {Pages} pages ({Count} rows) from {Entity}", pages, results.Count, entity);
        return results;
    }

    private class ODataPage<T>
    {
        [JsonPropertyName("value")]
        public List<T>? Value { get; set; }

        [JsonPropertyName("@odata.nextLink")]
        public string? NextLink { get; set; }
    }
}
