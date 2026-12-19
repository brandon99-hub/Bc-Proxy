using BcProxy.Models;
using BcProxy.Services;
using Microsoft.AspNetCore.Mvc;

namespace BcProxy.Controllers;

[ApiController]
[Route("[controller]")]
public class LearnersController : BcControllerBase
{
    private readonly LearnersService _learners;
    private readonly ILogger<LearnersController> _logger;

    public LearnersController(LearnersService learners, ILogger<LearnersController> logger)
    {
        _learners = learners;
        _logger = logger;
    }

    protected override ILogger Logger => _logger;

    /// <summary>
    /// Active learners of one grade, e.g. ?module=GRADE 9, with email, stream, gender and date of birth.
    /// Filtered and column-limited on the BC side, small pages, cached for a few minutes
    /// (add &amp;refresh=true to bypass the cache). Used to import brand-new students into the LMS.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(LearnersResult), 200)]
    public Task<ActionResult> List([FromQuery] string module, [FromQuery] bool refresh, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(module))
        {
            return Task.FromResult<ActionResult>(BadRequest(new
            {
                error = "Bad Request",
                message = "Query parameter 'module' is required. E.g. ?module=GRADE 9"
            }));
        }

        return Run($"learners for {module}", async () => Ok(await _learners.ListAsync(module, refresh, cancellationToken)));
    }

    /// <summary>Field names BC publishes for the learners page, read from $metadata (no learner rows are read).</summary>
    [HttpGet("schema")]
    [ProducesResponseType(typeof(List<SchemaProperty>), 200)]
    public Task<ActionResult> Schema(CancellationToken cancellationToken) =>
        Run("learners schema", async () => Ok(await _learners.SchemaAsync(cancellationToken)));
}
