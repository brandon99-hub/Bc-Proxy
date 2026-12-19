using BcProxy.Models;

namespace BcProxy.Services;

public class StudentFinancialsService
{
    private readonly ILogger<StudentFinancialsService> _logger;
    private readonly ODataClient _odata;
    private readonly string _studentfeesEntity;
    private readonly string _customerBalanceEntity;
    private readonly string _customerEntriesEntity;

    public StudentFinancialsService(
        HttpClient httpClient,
        ILogger<StudentFinancialsService> logger,
        IConfiguration configuration)
    {
        _logger = logger;
        _odata = new ODataClient(httpClient, logger);

        _studentfeesEntity = configuration["BusinessCentral:StudentfeesEntity"]
            ?? throw new InvalidOperationException("BusinessCentral:StudentfeesEntity is not configured");
        _customerBalanceEntity = configuration["BusinessCentral:CustomerBalanceEntity"]
            ?? throw new InvalidOperationException("BusinessCentral:CustomerBalanceEntity is not configured");
        _customerEntriesEntity = configuration["BusinessCentral:CustomerEntriesEntity"]
            ?? throw new InvalidOperationException("BusinessCentral:CustomerEntriesEntity is not configured");
    }

    // ─── Public API ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Lists the students that have fee lines in a grade (BC "Module"), e.g. "GRADE 9", optionally for one term.
    /// Used to import brand-new students into the LMS. Name and phone come from the customer balance entity.
    /// </summary>
    public async Task<List<StudentListItem>> ListStudentsAsync(
        string module, string? term = null, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Listing students for module {Module} term {Term}", module, term);

        var filter = ODataClient.And(
            ODataClient.Eq("Module", module),
            string.IsNullOrWhiteSpace(term) ? null : ODataClient.Eq("Term", term));
        var lines = await _odata.GetAllAsync<StudentFee>(_studentfeesEntity, filter, cancellationToken);
        var balances = await GetBalanceLookupAsync(cancellationToken);

        return lines
            .Where(l => !string.IsNullOrWhiteSpace(l.StudentNo))
            .GroupBy(l => l.StudentNo!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var first = g.First();
                balances.TryGetValue(g.Key, out var balance);
                return new StudentListItem
                {
                    StudentNo = g.Key,
                    Name = (balance?.Name ?? string.Empty).Trim(),
                    Phone = (balance?.PhoneNo ?? string.Empty).Trim(),
                    Programme = first.Programme ?? string.Empty,
                    Module = first.Module ?? module
                };
            })
            .OrderBy(s => s.StudentNo, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>All students of a grade with their fee breakdown for one term.</summary>
    public async Task<List<Grade10StudentFinancials>> GetModuleFinancialsAsync(
        string module,
        string term,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Fetching financials for module {Module} term {Term}", module, term);

        var feeLines = await _odata.GetAllAsync<StudentFee>(
            _studentfeesEntity,
            ODataClient.And(ODataClient.Eq("Module", module), ODataClient.Eq("Term", term)),
            cancellationToken);

        if (feeLines.Count == 0)
        {
            _logger.LogWarning("No Studentfees records found for {Module} term {Term}", module, term);
            return new List<Grade10StudentFinancials>();
        }

        var balanceDict = await GetBalanceLookupAsync(cancellationToken);

        // Receipts and credit notes are read in full (not by date): they are not tied to a term in BC.
        var allEntries = await GetCustomerEntriesAsync(null, cancellationToken);
        var entriesByStudent = allEntries
            .Where(e => !string.IsNullOrEmpty(e.StudentNo))
            .GroupBy(e => e.StudentNo!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var result = new List<Grade10StudentFinancials>();
        foreach (var studentGroup in feeLines
                     .Where(f => !string.IsNullOrEmpty(f.StudentNo))
                     .GroupBy(f => f.StudentNo!, StringComparer.OrdinalIgnoreCase))
        {
            balanceDict.TryGetValue(studentGroup.Key, out var balance);
            entriesByStudent.TryGetValue(studentGroup.Key, out var entries);
            result.Add(Build(studentGroup.Key, term, balance, studentGroup.ToList(), entries ?? new List<CustomerEntry>()));
        }

        _logger.LogInformation("Returning financials for {Count} students", result.Count);
        return result.OrderBy(s => s.StudentNo, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Kept for the old /students/grade10 route.</summary>
    public Task<List<Grade10StudentFinancials>> GetGrade10FinancialsAsync(
        string term, string? startDate = null, string? endDate = null, CancellationToken cancellationToken = default)
        => GetModuleFinancialsAsync("GRADE 10", term, cancellationToken);

    /// <summary>
    /// Financials for one student: this term's fee lines, the current balance, and EVERY receipt and credit
    /// note on the student's ledger. startDate/endDate are accepted for backwards compatibility and ignored.
    /// </summary>
    public async Task<Grade10StudentFinancials?> GetStudentFinancialsAsync(
        string studentNo,
        string term,
        string? startDate = null,
        string? endDate = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Fetching financials for student {StudentNo} term {Term}", studentNo, term);

        var feeLines = await _odata.GetAllAsync<StudentFee>(
            _studentfeesEntity,
            ODataClient.And(ODataClient.Eq("Student_No", studentNo), ODataClient.Eq("Term", term)),
            cancellationToken);

        if (feeLines.Count == 0)
        {
            _logger.LogWarning("No fee records for student {StudentNo} term {Term}; still returning balance and receipts", studentNo, term);
        }

        var balance = (await _odata.GetAllAsync<CustomerBalance>(
            _customerBalanceEntity, ODataClient.Eq("No", studentNo), cancellationToken)).FirstOrDefault();

        var entries = await GetCustomerEntriesAsync(studentNo, cancellationToken);

        return Build(studentNo, term, balance, feeLines, entries);
    }

    // ─── Helpers ────────────────────────────────────────────────────────────────

    internal static Grade10StudentFinancials Build(
        string studentNo, string term, CustomerBalance? balance, List<StudentFee> lines, List<CustomerEntry> entries)
    {
        var creditNotes = entries.Where(e => e.DocumentType == "Credit Memo").ToList();
        var receipts = entries.Where(e =>
            (e.DocumentType == "Payment" ||
             (string.IsNullOrWhiteSpace(e.DocumentType) && e.DocumentNo != null &&
              e.DocumentNo.StartsWith("RC-", StringComparison.OrdinalIgnoreCase)))
            && (e.Amount < 0 || e.CreditAmount > 0)).ToList();

        var first = lines.FirstOrDefault();
        var financials = new Grade10StudentFinancials
        {
            StudentNo = studentNo,
            Name = balance?.Name ?? string.Empty,
            Phone = balance?.PhoneNo ?? string.Empty,
            Programme = first?.Programme ?? string.Empty,
            Term = first?.Term ?? term,
            CurrentBalance = balance?.BalanceLcy ?? 0,
            Fees = lines.Select(l => new FeeLineItem
            {
                FeeCode = l.FeeItem ?? string.Empty,
                Description = l.Description ?? string.Empty,
                Amount = l.Amount
            }).ToList(),
            CreditNotes = creditNotes.Select(c => new CreditNoteLineItem
            {
                No = c.DocumentNo ?? string.Empty,
                AppliesToDocNo = "", // not available on customer ledger entries
                FeeItem = c.FeeItem ?? string.Empty,
                Amount = c.CreditAmount != 0 ? c.CreditAmount : Math.Abs(c.Amount),
                PostingDate = c.PostingDate ?? string.Empty
            }).ToList(),
            Receipts = receipts.Select(r => new ReceiptLineItem
            {
                No = r.DocumentNo ?? string.Empty,
                ExternalNo = r.ExternalDocumentNo ?? string.Empty,
                Description = r.Description ?? string.Empty,
                Amount = r.CreditAmount != 0 ? r.CreditAmount : Math.Abs(r.Amount),
                PostingDate = r.PostingDate ?? string.Empty
            }).ToList()
        };

        financials.TermTotalBilled = financials.Fees.Sum(f => f.Amount);
        financials.TotalCredited = financials.CreditNotes.Sum(c => c.Amount);
        financials.TotalPaid = financials.Receipts.Sum(r => r.Amount);
        financials.TermTotalCredited = financials.TotalCredited;
        financials.TermTotalPaid = financials.TotalPaid;
        return financials;
    }

    private async Task<Dictionary<string, CustomerBalance>> GetBalanceLookupAsync(CancellationToken cancellationToken)
    {
        var balances = await _odata.GetAllAsync<CustomerBalance>(_customerBalanceEntity, null, cancellationToken);
        return balances
            .Where(b => !string.IsNullOrEmpty(b.StudentNo))
            .GroupBy(b => b.StudentNo!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Every non-reversed ledger entry (optionally for one student). No date filter, on purpose.</summary>
    private Task<List<CustomerEntry>> GetCustomerEntriesAsync(string? studentNo, CancellationToken cancellationToken)
    {
        var filter = ODataClient.And(
            string.IsNullOrEmpty(studentNo) ? null : ODataClient.Eq("Student_No", studentNo),
            "Reversed eq false");
        return _odata.GetAllAsync<CustomerEntry>(_customerEntriesEntity, filter, cancellationToken);
    }
}
