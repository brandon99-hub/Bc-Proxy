using System.Net;
using BcProxy.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace BcProxy.Tests;

public class ODataClientTests
{
    private record Row(string? No);

    private class RowDto { public string? No { get; set; } }

    [Fact]
    public void Quote_doubles_single_quotes()
    {
        Assert.Equal("O''Brien", ODataClient.Quote("O'Brien"));
        Assert.Equal("'' or 1 eq 1 --", ODataClient.Quote("' or 1 eq 1 --"));
    }

    [Fact]
    public void Eq_cannot_be_broken_out_of_by_a_quote()
    {
        var filter = ODataClient.Eq("Student_No", "x' or Reversed eq true or Student_No eq 'y");
        // the whole input stays inside one string literal: every quote it contained is doubled
        Assert.Equal("Student_No eq 'x'' or Reversed eq true or Student_No eq ''y'", filter);
    }

    [Fact]
    public void And_skips_empty_conditions()
    {
        Assert.Equal("A eq '1' and B eq '2'", ODataClient.And("A eq '1'", null, "", "B eq '2'"));
        Assert.Equal("", ODataClient.And(null, " "));
    }

    [Fact]
    public async Task Follows_nextLink_until_every_page_is_read()
    {
        var bc = new FakeBusinessCentral(uri => uri.ToString().Contains("page2")
            ? (HttpStatusCode.OK, """{"value":[{"No":"3"}]}""")
            : uri.ToString().Contains("page1")
                ? (HttpStatusCode.OK, """{"value":[{"No":"2"}],"@odata.nextLink":"http://bc.test/odata/Rows?page2"}""")
                : (HttpStatusCode.OK, """{"value":[{"No":"1"}],"@odata.nextLink":"http://bc.test/odata/Rows?page1"}"""));

        var rows = await new ODataClient(bc.Client(), NullLogger.Instance)
            .GetAllAsync<RowDto>("Rows", null, CancellationToken.None);

        Assert.Equal(new[] { "1", "2", "3" }, rows.Select(r => r.No));
        Assert.Equal(3, bc.Requests.Count);
    }

    [Fact]
    public async Task Sends_the_filter_encoded_and_escaped()
    {
        var bc = new FakeBusinessCentral(_ => (HttpStatusCode.OK, """{"value":[]}"""));
        await new ODataClient(bc.Client(), NullLogger.Instance)
            .GetAllAsync<RowDto>("Rows", ODataClient.Eq("Name", "O'Brien & Sons"), CancellationToken.None);

        Assert.Equal("Name eq 'O''Brien & Sons'", FakeBusinessCentral.FilterOf(bc.Requests.Single()));
    }

    [Fact]
    public async Task A_business_central_error_becomes_BusinessCentralException_with_its_status()
    {
        var bc = new FakeBusinessCentral(_ => (HttpStatusCode.Unauthorized, "denied"));
        var ex = await Assert.ThrowsAsync<BusinessCentralException>(() =>
            new ODataClient(bc.Client(), NullLogger.Instance).GetAllAsync<RowDto>("Rows", null, CancellationToken.None));
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
    }

    [Fact]
    public async Task A_server_that_never_stops_paging_is_cut_off()
    {
        var bc = new FakeBusinessCentral(_ =>
            (HttpStatusCode.OK, """{"value":[{"No":"x"}],"@odata.nextLink":"http://bc.test/odata/Rows?again"}"""));
        await Assert.ThrowsAsync<BusinessCentralException>(() =>
            new ODataClient(bc.Client(), NullLogger.Instance).GetAllAsync<RowDto>("Rows", null, CancellationToken.None));
    }
}
