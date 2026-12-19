using BcProxy.Models;

namespace BcProxy.Services;

public class StandardFeesService
{
    private readonly ODataClient _odata;
    private readonly ILogger<StandardFeesService> _logger;
    private readonly string _termfeesEntity;

    public StandardFeesService(
        HttpClient httpClient,
        ILogger<StandardFeesService> logger,
        IConfiguration configuration)
    {
        _odata = new ODataClient(httpClient, logger);
        _logger = logger;
        _termfeesEntity = configuration["BusinessCentral:TermfeesEntity"]
            ?? throw new InvalidOperationException("BusinessCentral:TermfeesEntity is not configured");
    }

    public async Task<List<TermFee>> GetStandardFeesAsync(
        string? module,
        string? term,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Fetching Standard Fees for module {Module} term {Term}", module, term);

        var filter = ODataClient.And(
            string.IsNullOrWhiteSpace(module) ? null : ODataClient.Eq("Module", module),
            string.IsNullOrWhiteSpace(term) ? null : ODataClient.Eq("Term", term));
        return await _odata.GetAllAsync<TermFee>(_termfeesEntity, filter, cancellationToken);
    }
}
