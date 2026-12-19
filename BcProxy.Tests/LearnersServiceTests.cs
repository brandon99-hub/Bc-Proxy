using System.Net;
using System.Text;
using BcProxy.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace BcProxy.Tests;

public class LearnersServiceTests
{
    private static IConfiguration Config(int cacheMinutes = 10) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["BusinessCentral:Learners:Entity"] = "ActiveLearnersCard",
        ["BusinessCentral:Learners:ActiveStatus"] = "Active",
        ["BusinessCentral:Learners:PageSize"] = "100",
        ["BusinessCentral:Learners:CacheMinutes"] = cacheMinutes.ToString(),
    }).Build();

    private static LearnersService Service(HttpClient http, int cacheMinutes = 10) =>
        new(http, NullLogger<LearnersService>.Instance, Config(cacheMinutes), new MemoryCache(new MemoryCacheOptions()));

    private const string TwoLearners = """
        {"value":[
          {"No":"3301","Name":" Jane Wanjiru Kamau ","Gender":"Female","Date_of_Birth":"2011-05-12","Stream":"Kilimanjaro",
           "Status":"Active","Current_Module":"GRADE 9","Current_Term":"TERM 3","Next_Module":"GRADE 10","Programme":"CBC",
           "Student_Type":"Day","Intake_Academic_Year":"2024","E_Mail":"jane@example.com","Second_Email":"","Phone_No":"0700000001",
           "MobilePhoneNo":"","Billable_Parent_Account_Name":"Mary Kamau"},
          {"No":"3300","Name":"Peter Otieno","Gender":"Male","Date_of_Birth":"0001-01-01","Stream":"","Status":"Active",
           "Current_Module":"GRADE 9","E_Mail":""}
        ]}
        """;

    // ── the request itself ────────────────────────────────────────────────────

    [Fact]
    public async Task Reads_only_selected_plain_columns_filtered_by_grade_and_status()
    {
        var bc = new FakeBusinessCentral(_ => (HttpStatusCode.OK, TwoLearners));
        await Service(bc.Client()).ListAsync("grade 9", refresh: false, CancellationToken.None);

        var uri = bc.Requests.Single();
        Assert.EndsWith("/ActiveLearnersCard", uri.AbsolutePath);
        Assert.Equal("Current_Module eq 'GRADE 9' and Status eq 'Active'", FakeBusinessCentral.FilterOf(uri));

        var select = Uri.UnescapeDataString(uri.Query).Split("$select=")[1].Split('&')[0].Split(',');
        Assert.Contains("Stream", select);
        Assert.Contains("E_Mail", select);
        Assert.DoesNotContain(select, c => c.Contains("Balance", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("odata.maxpagesize=100", bc.PreferHeaders);
    }

    [Fact]
    public async Task A_quote_in_the_grade_cannot_break_out_of_the_filter()
    {
        var bc = new FakeBusinessCentral(_ => (HttpStatusCode.OK, TwoLearners));
        await Service(bc.Client()).ListAsync("x' or Status ne 'Active", false, CancellationToken.None);
        Assert.StartsWith("Current_Module eq 'X'' OR STATUS NE ''ACTIVE'", FakeBusinessCentral.FilterOf(bc.Requests.Single()));
    }

    // ── mapping ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Maps_and_trims_the_fields_the_lms_needs()
    {
        var bc = new FakeBusinessCentral(_ => (HttpStatusCode.OK, TwoLearners));
        var result = await Service(bc.Client()).ListAsync("GRADE 9", false, CancellationToken.None);

        Assert.Equal(2, result.Count);
        Assert.Equal(new[] { "3300", "3301" }, result.Learners.Select(l => l.StudentNo));   // sorted by number

        var jane = result.Learners.Single(l => l.StudentNo == "3301");
        Assert.Equal("Jane Wanjiru Kamau", jane.Name);
        Assert.Equal("Female", jane.Gender);
        Assert.Equal("2011-05-12", jane.DateOfBirth);
        Assert.Equal("Kilimanjaro", jane.Stream);
        Assert.Equal("jane@example.com", jane.Email);
        Assert.Equal("GRADE 9", jane.Module);
        Assert.Equal("GRADE 10", jane.NextModule);
        Assert.Equal("Mary Kamau", jane.BillableParent);

        var peter = result.Learners.Single(l => l.StudentNo == "3300");
        Assert.Null(peter.DateOfBirth);   // BC's empty date 0001-01-01 means "not recorded"
        Assert.Equal("", peter.Email);
    }

    // ── cache ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_second_call_is_served_from_the_cache_and_refresh_bypasses_it()
    {
        var bc = new FakeBusinessCentral(_ => (HttpStatusCode.OK, TwoLearners));
        var service = Service(bc.Client());

        var first = await service.ListAsync("GRADE 9", false, CancellationToken.None);
        var second = await service.ListAsync("GRADE 9", false, CancellationToken.None);
        Assert.False(first.FromCache);
        Assert.True(second.FromCache);
        Assert.Single(bc.Requests);

        var third = await service.ListAsync("GRADE 9", true, CancellationToken.None);
        Assert.False(third.FromCache);
        Assert.Equal(2, bc.Requests.Count);
    }

    // ── nothing matched ───────────────────────────────────────────────────────

    [Fact]
    public async Task When_no_learner_is_active_it_reports_the_statuses_BC_does_hold()
    {
        var bc = new FakeBusinessCentral(uri =>
            FakeBusinessCentral.FilterOf(uri).Contains("Status eq")
                ? (HttpStatusCode.OK, """{"value":[]}""")
                : (HttpStatusCode.OK, """{"value":[{"No":"1","Status":"Registered"},{"No":"2","Status":"Registered"},{"No":"3","Status":"Alumni"}]}"""));

        var result = await Service(bc.Client()).ListAsync("GRADE 9", false, CancellationToken.None);

        Assert.Equal(0, result.Count);
        Assert.Equal(2, result.StatusesSeen!["Registered"]);
        Assert.Equal(1, result.StatusesSeen["Alumni"]);
        Assert.Contains("Registered (2)", result.Hint);
        // the diagnostic read is still bounded: filtered by grade, two columns only
        var diagnostic = bc.Requests.Last();
        Assert.Equal("Current_Module eq 'GRADE 9'", FakeBusinessCentral.FilterOf(diagnostic));
        Assert.Contains("$select=No,Status", diagnostic.Query);
    }

    [Fact]
    public async Task An_empty_result_is_not_cached()
    {
        var bc = new FakeBusinessCentral(_ => (HttpStatusCode.OK, """{"value":[]}"""));
        var service = Service(bc.Client());
        await service.ListAsync("GRADE 9", false, CancellationToken.None);
        var again = await service.ListAsync("GRADE 9", false, CancellationToken.None);
        Assert.False(again.FromCache);
    }

    // ── one heavy query at a time ─────────────────────────────────────────────

    private class ConcurrencyProbe : HttpMessageHandler
    {
        private int _current;
        public int MaxConcurrent { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var now = Interlocked.Increment(ref _current);
            MaxConcurrent = Math.Max(MaxConcurrent, now);
            await Task.Delay(60, cancellationToken);
            Interlocked.Decrement(ref _current);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"value":[{"No":"1","Status":"Active"}]}""", Encoding.UTF8, "application/json")
            };
        }
    }

    [Fact]
    public async Task Two_simultaneous_requests_never_hit_BC_at_the_same_time()
    {
        var probe = new ConcurrencyProbe();
        var http = new HttpClient(probe) { BaseAddress = new Uri("http://bc.test/odata/") };
        var service = Service(http);

        await Task.WhenAll(
            service.ListAsync("GRADE 9", true, CancellationToken.None),
            service.ListAsync("GRADE 10", true, CancellationToken.None),
            service.ListAsync("GRADE 11", true, CancellationToken.None));

        Assert.Equal(1, probe.MaxConcurrent);
    }

    // ── schema (metadata only) ────────────────────────────────────────────────

    private const string Metadata = """
        <?xml version="1.0" encoding="utf-8"?>
        <edmx:Edmx xmlns:edmx="http://docs.oasis-open.org/odata/ns/edmx" Version="4.0">
          <edmx:DataServices>
            <Schema xmlns="http://docs.oasis-open.org/odata/ns/edm" Namespace="NAV">
              <EntityType Name="Learners"><Key><PropertyRef Name="No"/></Key>
                <Property Name="No" Type="Edm.String"/><Property Name="Balance_LCY" Type="Edm.Decimal"/></EntityType>
              <EntityType Name="ActiveLearnersCard"><Key><PropertyRef Name="No"/></Key>
                <Property Name="No" Type="Edm.String"/>
                <Property Name="Stream" Type="Edm.String"/>
                <Property Name="Date_of_Birth" Type="Edm.Date"/>
                <NavigationProperty Name="Parents" Type="Collection(NAV.Parents)"/>
              </EntityType>
              <EntityType Name="Other"><Property Name="Nope" Type="Edm.String"/></EntityType>
            </Schema>
          </edmx:DataServices>
        </edmx:Edmx>
        """;

    [Fact]
    public void Schema_lists_only_the_properties_of_the_configured_entity()
    {
        using var xml = new MemoryStream(Encoding.UTF8.GetBytes(Metadata));
        var properties = LearnersService.ReadProperties(xml, "ActiveLearnersCard");
        Assert.Equal(new[] { "No", "Stream", "Date_of_Birth" }, properties.Select(p => p.Name));
        Assert.Equal("Edm.Date", properties.Last().Type);
    }

    [Fact]
    public async Task Schema_endpoint_reads_metadata_and_no_learner_rows()
    {
        var bc = new FakeBusinessCentral(uri => uri.AbsolutePath.EndsWith("$metadata")
            ? (HttpStatusCode.OK, Metadata)
            : (HttpStatusCode.InternalServerError, "should not be called"));

        var properties = await Service(bc.Client()).SchemaAsync(CancellationToken.None);

        Assert.Contains(properties, p => p.Name == "Stream");
        Assert.Single(bc.Requests);
        Assert.EndsWith("/$metadata", bc.Requests[0].AbsolutePath);
    }
}
