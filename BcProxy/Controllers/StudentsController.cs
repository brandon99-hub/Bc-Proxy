using BcProxy.Models;
using BcProxy.Services;
using Microsoft.AspNetCore.Mvc;

namespace BcProxy.Controllers;

[ApiController]
[Route("[controller]")]
public class StudentsController : ControllerBase
{
    private readonly StudentFinancialsService _financialsService;
    private readonly ILogger<StudentsController> _logger;

    public StudentsController(StudentFinancialsService financialsService, ILogger<StudentsController> logger)
    {
        _financialsService = financialsService;
        _logger = logger;
    }

    /// <summary>
    /// List the students that have fee lines in a grade, e.g. ?module=GRADE 9 (optionally &amp;term=TERM 1).
    /// Used to import brand-new students into the LMS. Returns student number, name, phone, programme, module.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(List<StudentListItem>), 200)]
    public Task<ActionResult> ListStudents(
        [FromQuery] string module,
        [FromQuery] string? term,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(module))
        {
            return Task.FromResult<ActionResult>(BadRequest(new { error = "Bad Request", message = "Query parameter 'module' is required. E.g. ?module=GRADE 9" }));
        }

        return Run($"list students for {module}", async () =>
        {
            var result = await _financialsService.ListStudentsAsync(
                module.Trim().ToUpper(), string.IsNullOrWhiteSpace(term) ? null : term.Trim().ToUpper(), cancellationToken);
            return Ok(result);
        });
    }

    /// <summary>
    /// Financial data for ALL students of a grade for a term: ?module=GRADE 9&amp;term=TERM 1
    /// </summary>
    [HttpGet("financials")]
    [ProducesResponseType(typeof(List<Grade10StudentFinancials>), 200)]
    public Task<ActionResult> GetModuleFinancials(
        [FromQuery] string module,
        [FromQuery] string term,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(module) || string.IsNullOrWhiteSpace(term))
        {
            return Task.FromResult<ActionResult>(BadRequest(new { error = "Bad Request", message = "Query parameters 'module' and 'term' are required. E.g. ?module=GRADE 9&term=TERM 1" }));
        }

        return Run($"financials for {module} {term}", async () =>
        {
            var result = await _financialsService.GetModuleFinancialsAsync(
                module.Trim().ToUpper(), term.Trim().ToUpper(), cancellationToken);
            return result.Count == 0
                ? NotFound(new { error = "Not Found", message = $"No students found for '{module}' in term '{term}'" })
                : Ok(result);
        });
    }

    /// <summary>Old route kept for existing callers: the same as /students/financials?module=GRADE 10.</summary>
    [HttpGet("grade10")]
    [ProducesResponseType(typeof(List<Grade10StudentFinancials>), 200)]
    public Task<ActionResult> GetGrade10Financials(
        [FromQuery] string term,
        [FromQuery] string? startDate,
        [FromQuery] string? endDate,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(term))
        {
            return Task.FromResult<ActionResult>(BadRequest(new { error = "Bad Request", message = "Query parameter 'term' is required. E.g. ?term=TERM 1" }));
        }

        return Run($"grade 10 financials {term}", async () =>
        {
            var result = await _financialsService.GetModuleFinancialsAsync("GRADE 10", term.Trim().ToUpper(), cancellationToken);
            return result.Count == 0
                ? NotFound(new { error = "Not Found", message = $"No Grade 10 students found for term '{term}'" })
                : Ok(result);
        });
    }

    /// <summary>
    /// Financial data for one student by student number: this term's fee lines, the current balance and
    /// every receipt / credit note on the ledger. startDate/endDate are accepted but ignored.
    /// </summary>
    [HttpGet("{studentNo}/financials")]
    [ProducesResponseType(typeof(Grade10StudentFinancials), 200)]
    public Task<ActionResult> GetStudentFinancials(
        string studentNo,
        [FromQuery] string term,
        [FromQuery] string? startDate,
        [FromQuery] string? endDate,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(term))
        {
            return Task.FromResult<ActionResult>(BadRequest(new { error = "Bad Request", message = "Query parameter 'term' is required. E.g. ?term=TERM 1" }));
        }

        return Run($"financials for student {studentNo}", async () =>
        {
            var result = await _financialsService.GetStudentFinancialsAsync(studentNo, term.Trim().ToUpper(), startDate, endDate, cancellationToken);
            return result == null
                ? NotFound(new { error = "Not Found", message = $"No records found for student '{studentNo}' in term '{term}'" })
                : Ok(result);
        });
    }

    /// <summary>One place for the error handling every endpoint needs.</summary>
    private async Task<ActionResult> Run(string what, Func<Task<ActionResult>> work)
    {
        try
        {
            _logger.LogInformation("GET {Operation}", what);
            return await work();
        }
        catch (BusinessCentralException ex)
        {
            _logger.LogError(ex, "BC error during {Operation}", what);
            return ex.StatusCode.HasValue
                ? StatusCode((int)ex.StatusCode.Value, new { error = "Business Central Error", message = ex.Message })
                : StatusCode(502, new { error = "Bad Gateway", message = "Failed to reach Business Central" });
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP error during {Operation}", what);
            return StatusCode(502, new { error = "Bad Gateway", message = "Failed to reach Business Central" });
        }
        catch (TaskCanceledException)
        {
            _logger.LogError("Timeout during {Operation}", what);
            return StatusCode(504, new { error = "Gateway Timeout", message = "Request to Business Central timed out" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during {Operation}", what);
            return StatusCode(500, new { error = "Internal Server Error", message = "An unexpected error occurred" });
        }
    }
}
