using System.Net;
using BcProxy.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace BcProxy.Tests;

public class StudentFinancialsServiceTests
{
    private static IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["BusinessCentral:StudentfeesEntity"] = "Studentfees",
        ["BusinessCentral:CustomerBalanceEntity"] = "customerbalance",
        ["BusinessCentral:CustomerEntriesEntity"] = "CustomerEntries",
        ["BusinessCentral:TermfeesEntity"] = "Termfees",
    }).Build();

    private static StudentFinancialsService Service(FakeBusinessCentral bc) =>
        new(bc.Client(), NullLogger<StudentFinancialsService>.Instance, Config());

    // Three receipts posted on very different dates (one before the term, one after it, one far in the future),
    // one credit memo, one reversed-looking row the server already filters out.
    private static (HttpStatusCode, string) Route(Uri uri)
    {
        var path = uri.AbsolutePath;
        if (path.EndsWith("/Studentfees"))
            return (HttpStatusCode.OK, """
                {"value":[
                  {"Student_No":"S1","Module":"GRADE 9","Programme":"CBC","Term":"TERM 1","Fee_Item":"TUITION","Description":"Tuition","Amount":50000},
                  {"Student_No":"S1","Module":"GRADE 9","Programme":"CBC","Term":"TERM 1","Fee_Item":"LUNCH","Description":"Lunch","Amount":8000}
                ]}
                """);
        if (path.EndsWith("/customerbalance"))
            return (HttpStatusCode.OK, """
                {"value":[
                  {"No":"S1","Name":"Jane Wanjiru","Phone_No":"0700000001","Balance_LCY":18000},
                  {"No":"S2","Name":"John Otieno","Phone_No":"0700000002","Balance_LCY":0}
                ]}
                """);
        if (path.EndsWith("/CustomerEntries"))
            return (HttpStatusCode.OK, """
                {"value":[
                  {"Document_No":"RC-1","Document_Type":"Payment","Student_No":"S1","Posting_Date":"2025-11-20","Amount":-20000,"Credit_Amount":20000,"Reversed":false},
                  {"Document_No":"RC-2","Document_Type":"Payment","Student_No":"S1","Posting_Date":"2026-02-10","Amount":-15000,"Credit_Amount":15000,"Reversed":false},
                  {"Document_No":"RC-3","Document_Type":"Payment","Student_No":"S1","Posting_Date":"2026-09-01","Amount":-5000,"Credit_Amount":5000,"Reversed":false},
                  {"Document_No":"CM-1","Document_Type":"Credit Memo","Student_No":"S1","Posting_Date":"2026-03-01","Amount":-2000,"Credit_Amount":2000,"Reversed":false}
                ]}
                """);
        return (HttpStatusCode.NotFound, "unknown " + path);
    }

    [Fact]
    public async Task Every_receipt_is_returned_whatever_its_posting_date()
    {
        var bc = new FakeBusinessCentral(Route);
        var result = await Service(bc).GetStudentFinancialsAsync("S1", "TERM 1", "2026-01-05", "2026-04-03");

        Assert.NotNull(result);
        Assert.Equal(new[] { "RC-1", "RC-2", "RC-3" }, result!.Receipts.Select(r => r.No));
        Assert.Equal(40000m, result.TotalPaid);
        Assert.Equal(result.TotalPaid, result.TermTotalPaid);          // legacy alias carries the same all-time value
        Assert.Equal(2000m, result.TotalCredited);
        Assert.Equal(58000m, result.TermTotalBilled);
        Assert.Equal(18000m, result.CurrentBalance);
    }

    [Fact]
    public async Task The_date_parameters_are_ignored_and_never_reach_business_central()
    {
        var bc = new FakeBusinessCentral(Route);
        await Service(bc).GetStudentFinancialsAsync("S1", "TERM 1", "2026-01-05", "2026-04-03");

        var ledger = bc.Requests.Single(r => r.AbsolutePath.EndsWith("/CustomerEntries"));
        var filter = FakeBusinessCentral.FilterOf(ledger);
        Assert.DoesNotContain("Posting_Date", filter);
        Assert.Contains("Student_No eq 'S1'", filter);
        Assert.Contains("Reversed eq false", filter);
    }

    [Fact]
    public async Task A_student_number_with_a_quote_is_escaped_in_every_request()
    {
        var bc = new FakeBusinessCentral(Route);
        await Service(bc).GetStudentFinancialsAsync("S'1", "TERM 1");

        foreach (var request in bc.Requests.Where(r => FakeBusinessCentral.FilterOf(r).Contains("Student_No") || FakeBusinessCentral.FilterOf(r).Contains("No eq")))
            Assert.Contains("S''1", FakeBusinessCentral.FilterOf(request));
    }

    [Fact]
    public async Task Listing_a_grade_returns_name_and_phone_for_each_student_once()
    {
        var bc = new FakeBusinessCentral(Route);
        var list = await Service(bc).ListStudentsAsync("GRADE 9", "TERM 1");

        var only = Assert.Single(list);                                  // two fee lines, one student
        Assert.Equal("S1", only.StudentNo);
        Assert.Equal("Jane Wanjiru", only.Name);
        Assert.Equal("0700000001", only.Phone);
        Assert.Equal("GRADE 9", only.Module);

        var fees = bc.Requests.First(r => r.AbsolutePath.EndsWith("/Studentfees"));
        Assert.Equal("Module eq 'GRADE 9' and Term eq 'TERM 1'", FakeBusinessCentral.FilterOf(fees));
    }

    [Fact]
    public async Task The_bulk_path_reads_the_ledger_once_not_once_per_student()
    {
        var bc = new FakeBusinessCentral(Route);
        var all = await Service(bc).GetModuleFinancialsAsync("GRADE 9", "TERM 1");

        Assert.Single(all);
        Assert.Equal(40000m, all[0].TotalPaid);
        Assert.Equal(1, bc.Requests.Count(r => r.AbsolutePath.EndsWith("/CustomerEntries")));
    }

    [Fact]
    public void Receipts_without_a_document_type_are_recognised_by_their_RC_prefix()
    {
        var entries = new List<BcProxy.Models.CustomerEntry>
        {
            new() { DocumentNo = "RC-9", StudentNo = "S1", Amount = -700, CreditAmount = 700 },
            new() { DocumentNo = "INV-9", StudentNo = "S1", Amount = 900 },
        };
        var result = StudentFinancialsService.Build("S1", "TERM 1", null, new(), entries);
        Assert.Equal(700m, result.TotalPaid);
    }
}
