using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using YeaFlow.SapConnector.ServiceLayer;

namespace YeaFlow.UnitTests.Connector;

public sealed class SapPreflightTests : IDisposable
{
    private readonly FakeServiceLayer _sl = new();
    private readonly ServiceLayerClient _client;

    public SapPreflightTests()
    {
        var options = new ServiceLayerCompanyOptions { BaseUrl = new Uri("https://sap.local:50000/b1s/v2/"), CompanyDb = "SBO_TEST", UserName = "u", Password = "p" };
        _client = new ServiceLayerClient(new HttpClient(_sl), options, TimeProvider.System, NullLogger<ServiceLayerClient>.Instance);
    }

    public void Dispose()
    {
        _client.Dispose();
        _sl.Dispose();
    }

    private static Task<HttpResponseMessage> Ok(string body) => Task.FromResult(FakeServiceLayer.Json(HttpStatusCode.OK, body));

    private static Task<HttpResponseMessage> NotFound() =>
        Task.FromResult(FakeServiceLayer.Json(HttpStatusCode.NotFound, """{"error":{"code":"-2028","message":"No matching records found (ODBC -2028)"}}"""));

    private static Task<HttpResponseMessage> HealthySap(HttpRequestMessage request)
    {
        var path = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
        return path switch
        {
            _ when path.Contains("/Orders?", StringComparison.Ordinal) => Ok("""{"value":[]}"""),
            _ when path.Contains("BusinessPartners('C00042')", StringComparison.Ordinal) => Ok("""{"CardCode":"C00042","CardName":"Mama Mboga","CardType":"cCustomer","Frozen":"tNO"}"""),
            _ when path.Contains("Items('A1001')", StringComparison.Ordinal) => Ok("""{"ItemCode":"A1001","ItemName":"Maize flour","SalesItem":"tYES","Frozen":"tNO"}"""),
            _ when path.Contains("Items('A2040')", StringComparison.Ordinal) => Ok("""{"ItemCode":"A2040","ItemName":"Cooking oil","SalesItem":"tYES","Frozen":"tNO"}"""),
            _ when path.Contains("Warehouses('NBO01')", StringComparison.Ordinal) => Ok("""{"WarehouseCode":"NBO01","WarehouseName":"Nairobi"}"""),
            _ when path.Contains("VatGroups('VAT16')", StringComparison.Ordinal) => Ok("""{"Code":"VAT16","Name":"Output VAT 16%","Inactive":"tNO"}"""),
            _ => NotFound(),
        };
    }

    [Fact]
    public async Task AllChecksPass_OnAReadyCompany_AndOnlyReadsFromSap()
    {
        _sl.Respond = (r, _) => HealthySap(r);

        var checks = await new SapPreflight(_client).RunAsync(PreflightCodes.SampleOrder, CancellationToken.None);

        Assert.All(checks, c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));
        Assert.Equal(7, checks.Count);
        Assert.All(_sl.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.Contains(_sl.Requests, r => r.Path.Contains("U_YF_TxnId%20eq%20%27YF-PREFLIGHT%27", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MissingUdf_AndMissingItem_AndSupplierAsCustomer_Fail()
    {
        _sl.Respond = (r, _) =>
        {
            var path = Uri.UnescapeDataString(r.RequestUri!.PathAndQuery);
            if (path.Contains("/Orders?", StringComparison.Ordinal))
            {
                return Task.FromResult(FakeServiceLayer.Json(HttpStatusCode.BadRequest, """{"error":{"code":"-1000","message":"Invalid property name: U_YF_TxnId"}}"""));
            }

            if (path.Contains("BusinessPartners", StringComparison.Ordinal))
            {
                return Ok("""{"CardCode":"C00042","CardName":"Supplier","CardType":"cSupplier","Frozen":"tNO"}""");
            }

            return path.Contains("Items('A2040')", StringComparison.Ordinal) ? NotFound() : HealthySap(r);
        };

        var checks = await new SapPreflight(_client).RunAsync(PreflightCodes.SampleOrder, CancellationToken.None);

        var failed = checks.Where(c => !c.Passed).Select(c => c.Name).ToList();
        Assert.Equal(["UDF U_YF_TxnId on sales orders", "Customer C00042", "Item A2040"], failed);
        Assert.Contains("YF_TxnId", checks.Single(c => c.Name.StartsWith("UDF", StringComparison.Ordinal)).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailedLogin_StopsAfterTheFirstCheck()
    {
        using var refusing = new RefusingLogin();
        var options = new ServiceLayerCompanyOptions { BaseUrl = new Uri("https://sap.local:50000/b1s/v2/"), CompanyDb = "SBO_TEST", UserName = "u", Password = "wrong" };
        using var client = new ServiceLayerClient(new HttpClient(refusing), options, TimeProvider.System, NullLogger<ServiceLayerClient>.Instance);

        var check = Assert.Single(await new SapPreflight(client).RunAsync(PreflightCodes.SampleOrder, CancellationToken.None));

        Assert.False(check.Passed);
        Assert.Contains("Invalid login credential", check.Detail, StringComparison.Ordinal);
        Assert.Contains("password", check.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Codes_ComeFromTheCommandLine_WithSampleOrderDefaults()
    {
        var config = new ConfigurationBuilder().AddCommandLine(["--customer", "C20000", "--items", "LM4029, LM4030"]).Build();

        var codes = SapPreflight.CodesFrom(config);

        Assert.Equal("C20000", codes.Customer);
        Assert.Equal(["LM4029", "LM4030"], codes.Items);
        Assert.Equal("NBO01", codes.Warehouse);
        Assert.Equal("VAT16", codes.TaxCode);
    }

    private sealed class RefusingLogin : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(FakeServiceLayer.Json(HttpStatusCode.Unauthorized, """{"error":{"code":"100000027","message":"Invalid login credential."}}"""));
    }
}
