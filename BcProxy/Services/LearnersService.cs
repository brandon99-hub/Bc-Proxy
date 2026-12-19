using System.Text.Json.Serialization;
using System.Xml;
using BcProxy.Models;
using Microsoft.Extensions.Caching.Memory;

namespace BcProxy.Services;

/// <summary>
/// Reads learners for the LMS "import new students" screen from the BC Active Learners Card.
///
/// Why it is careful: that page (like Learners) carries calculated fields such as Balance_LCY, and a
/// Card also returns its sub-lists. Reading it without $select and $filter makes BC compute everything
/// for every learner, which hung the page and locked the database. So every request here
///   - filters on the grade (Current_Module) and the status (default Active),
///   - selects only plain columns (never Balance_LCY),
///   - asks for small pages,
///   - runs one at a time, and
///   - is cached briefly so a second click is free.
/// </summary>
public class LearnersService
{
    private readonly ILogger<LearnersService> _logger;
    private readonly ODataClient _odata;
    private readonly HttpClient _http;
    private readonly IMemoryCache _cache;
    private readonly string _entity;
    private readonly string _activeStatus;
    private readonly int _pageSize;
    private readonly TimeSpan _cacheFor;

    // Typed clients are transient, so the "one heavy query at a time" gate has to be static.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Plain columns only. Anything computed (Balance_LCY, ...) must never be added here.</summary>
    internal static readonly string[] SelectedColumns =
    {
        "No", "Name", "Gender", "Date_of_Birth", "Stream", "Status", "Current_Module", "Current_Term",
        "Next_Module", "Programme", "Student_Type", "Intake_Academic_Year", "E_Mail", "Second_Email",
        "Phone_No", "MobilePhoneNo", "Billable_Parent_Account_Name"
    };

    public LearnersService(
        HttpClient httpClient,
        ILogger<LearnersService> logger,
        IConfiguration configuration,
        IMemoryCache cache)
    {
        _http = httpClient;
        _logger = logger;
        _cache = cache;
        _odata = new ODataClient(httpClient, logger);
        _entity = configuration["BusinessCentral:Learners:Entity"] ?? "ActiveLearnersCard";
        _activeStatus = configuration["BusinessCentral:Learners:ActiveStatus"] ?? "Active";
        _pageSize = int.TryParse(configuration["BusinessCentral:Learners:PageSize"], out var size) && size > 0 ? size : 100;
        _cacheFor = TimeSpan.FromMinutes(
            int.TryParse(configuration["BusinessCentral:Learners:CacheMinutes"], out var minutes) && minutes >= 0 ? minutes : 10);
    }

    public async Task<LearnersResult> ListAsync(string module, bool refresh, CancellationToken cancellationToken)
    {
        module = module.Trim().ToUpperInvariant();
        var cacheKey = $"learners:{_entity}:{module}:{_activeStatus}";

        if (!refresh && _cache.TryGetValue(cacheKey, out LearnersResult? cached) && cached != null)
        {
            return new LearnersResult
            {
                Module = cached.Module, Status = cached.Status, Learners = cached.Learners,
                StatusesSeen = cached.StatusesSeen, Hint = cached.Hint, FromCache = true
            };
        }

        await Gate.WaitAsync(cancellationToken);
        try
        {
            // Someone else may have filled the cache while we waited for the gate.
            if (!refresh && _cache.TryGetValue(cacheKey, out cached) && cached != null)
            {
                return new LearnersResult
                {
                    Module = cached.Module, Status = cached.Status, Learners = cached.Learners,
                    StatusesSeen = cached.StatusesSeen, Hint = cached.Hint, FromCache = true
                };
            }

            var filter = ODataClient.And(
                ODataClient.Eq("Current_Module", module),
                ODataClient.Eq("Status", _activeStatus));

            var rows = await GetBoundedAsync<LearnerRow>(filter, SelectedColumns, cancellationToken);
            var result = new LearnersResult
            {
                Module = module,
                Status = _activeStatus,
                Learners = rows
                    .Where(r => !string.IsNullOrWhiteSpace(r.No))
                    .OrderBy(r => r.No, StringComparer.OrdinalIgnoreCase)
                    .Select(Map)
                    .ToList()
            };

            if (result.Learners.Count == 0)
            {
                result.StatusesSeen = await StatusesSeenAsync(module, cancellationToken);
                result.Hint = result.StatusesSeen.Count == 0
                    ? $"Business Central has no learners in {module}. Check the grade name."
                    : $"No learner in {module} has status '{_activeStatus}'. Statuses found: "
                      + string.Join(", ", result.StatusesSeen.Select(kv => $"{kv.Key} ({kv.Value})")) + ".";
            }

            if (_cacheFor > TimeSpan.Zero && result.Learners.Count > 0) _cache.Set(cacheKey, result, _cacheFor);
            return result;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// The property names BC publishes for the learners entity, read from $metadata. Reads no learner rows,
    /// so it is safe to call at any time.
    /// </summary>
    public async Task<List<SchemaProperty>> SchemaAsync(CancellationToken cancellationToken)
    {
        // BaseAddress is .../ODataV4/Company('...')/ ; $metadata sits one level up.
        var metadata = new Uri(_http.BaseAddress!, "../$metadata");
        using var request = new HttpRequestMessage(HttpMethod.Get, metadata);
        request.Headers.TryAddWithoutValidation("Accept", "application/xml");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new BusinessCentralException($"Business Central API returned {response.StatusCode} for $metadata", response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return ReadProperties(stream, _entity);
    }

    // ─── internals ──────────────────────────────────────────────────────────────

    /// <summary>The only way this class reads BC. Refuses an unfiltered or unselected read.</summary>
    private Task<List<T>> GetBoundedAsync<T>(string filter, IEnumerable<string> select, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(filter))
            throw new InvalidOperationException($"Refusing to read {_entity} without a $filter.");
        var columns = select.ToArray();
        if (columns.Length == 0)
            throw new InvalidOperationException($"Refusing to read {_entity} without a $select.");
        if (columns.Any(c => c.Contains("Balance", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Refusing to select a calculated balance field.");

        return _odata.GetAllAsync<T>(_entity, filter, cancellationToken, columns, _pageSize);
    }

    private async Task<Dictionary<string, int>> StatusesSeenAsync(string module, CancellationToken cancellationToken)
    {
        var rows = await GetBoundedAsync<StatusOnlyRow>(
            ODataClient.Eq("Current_Module", module), new[] { "No", "Status" }, cancellationToken);
        return rows
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Status) ? "(blank)" : r.Status!.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
    }

    private static LearnerItem Map(LearnerRow r) => new()
    {
        StudentNo = (r.No ?? string.Empty).Trim(),
        Name = (r.Name ?? string.Empty).Trim(),
        Gender = (r.Gender ?? string.Empty).Trim(),
        DateOfBirth = string.IsNullOrWhiteSpace(r.DateOfBirth) || r.DateOfBirth.StartsWith("0001") ? null : r.DateOfBirth,
        Stream = (r.Stream ?? string.Empty).Trim(),
        Status = (r.Status ?? string.Empty).Trim(),
        Module = (r.CurrentModule ?? string.Empty).Trim(),
        Term = (r.CurrentTerm ?? string.Empty).Trim(),
        NextModule = (r.NextModule ?? string.Empty).Trim(),
        Programme = (r.Programme ?? string.Empty).Trim(),
        StudentType = (r.StudentType ?? string.Empty).Trim(),
        IntakeYear = (r.IntakeYear ?? string.Empty).Trim(),
        Email = (r.Email ?? string.Empty).Trim(),
        SecondEmail = (r.SecondEmail ?? string.Empty).Trim(),
        Phone = (r.Phone ?? string.Empty).Trim(),
        MobilePhone = (r.MobilePhone ?? string.Empty).Trim(),
        BillableParent = (r.BillableParent ?? string.Empty).Trim()
    };

    internal static List<SchemaProperty> ReadProperties(Stream xml, string entity)
    {
        var found = new List<SchemaProperty>();
        using var reader = XmlReader.Create(xml, new XmlReaderSettings { Async = false, DtdProcessing = DtdProcessing.Prohibit });
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "EntityType" || reader.GetAttribute("Name") != entity)
                continue;

            using var entityReader = reader.ReadSubtree();
            entityReader.Read(); // the EntityType element itself
            while (entityReader.Read())
            {
                if (entityReader.NodeType == XmlNodeType.Element && entityReader.LocalName == "Property" && entityReader.Depth == 1)
                {
                    found.Add(new SchemaProperty
                    {
                        Name = entityReader.GetAttribute("Name") ?? string.Empty,
                        Type = entityReader.GetAttribute("Type") ?? string.Empty
                    });
                }
            }
            break;
        }
        return found;
    }

    // ─── BC row shapes ──────────────────────────────────────────────────────────

    private class StatusOnlyRow
    {
        [JsonPropertyName("Status")] public string? Status { get; set; }
    }

    private class LearnerRow
    {
        [JsonPropertyName("No")] public string? No { get; set; }
        [JsonPropertyName("Name")] public string? Name { get; set; }
        [JsonPropertyName("Gender")] public string? Gender { get; set; }
        [JsonPropertyName("Date_of_Birth")] public string? DateOfBirth { get; set; }
        [JsonPropertyName("Stream")] public string? Stream { get; set; }
        [JsonPropertyName("Status")] public string? Status { get; set; }
        [JsonPropertyName("Current_Module")] public string? CurrentModule { get; set; }
        [JsonPropertyName("Current_Term")] public string? CurrentTerm { get; set; }
        [JsonPropertyName("Next_Module")] public string? NextModule { get; set; }
        [JsonPropertyName("Programme")] public string? Programme { get; set; }
        [JsonPropertyName("Student_Type")] public string? StudentType { get; set; }
        [JsonPropertyName("Intake_Academic_Year")] public string? IntakeYear { get; set; }
        [JsonPropertyName("E_Mail")] public string? Email { get; set; }
        [JsonPropertyName("Second_Email")] public string? SecondEmail { get; set; }
        [JsonPropertyName("Phone_No")] public string? Phone { get; set; }
        [JsonPropertyName("MobilePhoneNo")] public string? MobilePhone { get; set; }
        [JsonPropertyName("Billable_Parent_Account_Name")] public string? BillableParent { get; set; }
    }
}

public class SchemaProperty
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
}
