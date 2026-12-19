namespace BcProxy.Models;

/// <summary>One active learner as returned by GET /learners?module=GRADE 9 (read from the BC Active Learners Card).</summary>
public class LearnerItem
{
    public string StudentNo { get; set; } = string.Empty;

    /// <summary>Full name exactly as held in Business Central (one field; the LMS splits it).</summary>
    public string Name { get; set; } = string.Empty;

    public string Gender { get; set; } = string.Empty;
    public string? DateOfBirth { get; set; }
    public string Stream { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;

    /// <summary>The grade as BC names it, e.g. "GRADE 9".</summary>
    public string Module { get; set; } = string.Empty;

    public string Term { get; set; } = string.Empty;
    public string NextModule { get; set; } = string.Empty;
    public string Programme { get; set; } = string.Empty;
    public string StudentType { get; set; } = string.Empty;
    public string IntakeYear { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string SecondEmail { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string MobilePhone { get; set; } = string.Empty;
    public string BillableParent { get; set; } = string.Empty;
}

/// <summary>Body of GET /learners.</summary>
public class LearnersResult
{
    public string Module { get; set; } = string.Empty;

    /// <summary>The BC status that was requested (only these learners are returned).</summary>
    public string Status { get; set; } = string.Empty;

    public int Count => Learners.Count;
    public List<LearnerItem> Learners { get; set; } = new();

    /// <summary>True when this answer came from the proxy's short-lived cache.</summary>
    public bool FromCache { get; set; }

    /// <summary>Filled only when no learner matched: the statuses BC does hold for that grade.</summary>
    public Dictionary<string, int>? StatusesSeen { get; set; }
    public string? Hint { get; set; }
}
