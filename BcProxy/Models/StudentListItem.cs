namespace BcProxy.Models;

/// <summary>One student as listed by GET /students?module=GRADE 9 (used to import new students into the LMS).</summary>
public class StudentListItem
{
    public string StudentNo { get; set; } = string.Empty;

    /// <summary>Full name exactly as held in Business Central (one field; the LMS splits it).</summary>
    public string Name { get; set; } = string.Empty;

    public string Phone { get; set; } = string.Empty;
    public string Programme { get; set; } = string.Empty;

    /// <summary>The grade, as BC names it, e.g. "GRADE 9".</summary>
    public string Module { get; set; } = string.Empty;
}
