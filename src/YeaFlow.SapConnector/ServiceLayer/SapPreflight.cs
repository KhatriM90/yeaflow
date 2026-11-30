using System.Text.Json.Nodes;
using YeaFlow.Sap.Contracts.Documents;

namespace YeaFlow.SapConnector.ServiceLayer;

/// <summary>Master data codes the preflight looks up; defaults are the codes on the sample sales order screen (SAL02).</summary>
public sealed record PreflightCodes(string Customer, IReadOnlyList<string> Items, string Warehouse, string TaxCode)
{
    public static readonly PreflightCodes SampleOrder = new("C00042", ["A1001", "A2040"], "NBO01", "VAT16");
}

public sealed record PreflightCheck(string Name, bool Passed, string Detail);

/// <summary>
/// Read-only readiness check for a real SAP test company (run with <c>--check-sap</c>): Service Layer login, the
/// <c>U_YF_TxnId</c> UDF on sales orders, and the customer, items, warehouse and tax code a test order will use.
/// It never creates or changes anything in SAP.
/// Service Layer entities read (VERIFY field names against the installed $metadata): Login, Orders (DocEntry, U_YF_TxnId),
/// BusinessPartners (CardCode, CardName, CardType, Frozen), Items (ItemCode, ItemName, SalesItem, Frozen),
/// Warehouses (WarehouseCode, WarehouseName), VatGroups (Code, Name, Inactive).
/// </summary>
public sealed class SapPreflight
{
    private readonly ServiceLayerClient _client;

    public SapPreflight(ServiceLayerClient client) => _client = client;

    public async Task<IReadOnlyList<PreflightCheck>> RunAsync(PreflightCodes codes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var checks = new List<PreflightCheck>();
        try
        {
            await _client.TestConnectionAsync(cancellationToken);
            checks.Add(new("Log in to Service Layer", true, $"Logged in to company database {_client.CompanyDb}."));
        }
        catch (ServiceLayerException ex)
        {
            var hint = ex.Kind == ServiceLayerFailureKind.AuthenticationFailed
                ? "Check the company database name, user name and password."
                : ex.InnerException is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }
                    ? "Copy the certificate fingerprint from your browser into TrustedServiceLayerCertificates."
                    : "Check the Service Layer URL, that the SAP server is on, and that this computer can reach it.";
            checks.Add(new("Log in to Service Layer", false, $"{ex.Message} {hint}"));
            return checks;
        }

        checks.Add(await CheckAsync(
            $"UDF {SapUdf.TransactionId} on sales orders",
            $"Orders?$select=DocEntry&$filter={Uri.EscapeDataString($"{SapUdf.TransactionId} eq 'YF-PREFLIGHT'")}&$top=1",
            _ => null,
            notFoundOrRejected: $"Service Layer does not know {SapUdf.TransactionId}. Add the UDF YF_TxnId (alphanumeric, 50) to Marketing Documents > Title, then restart Service Layer.",
            cancellationToken));

        checks.Add(await CheckAsync(
            $"Customer {codes.Customer}",
            $"BusinessPartners({Key(codes.Customer)})?$select=CardCode,CardName,CardType,Frozen",
            bp => (string?)bp["CardType"] != "cCustomer" ? $"{codes.Customer} is not a customer."
                : (string?)bp["Frozen"] == "tYES" ? $"{codes.Customer} is inactive."
                : null,
            notFoundOrRejected: $"No business partner {codes.Customer}.",
            cancellationToken,
            describe: bp => (string?)bp["CardName"]));

        foreach (var item in codes.Items)
        {
            checks.Add(await CheckAsync(
                $"Item {item}",
                $"Items({Key(item)})?$select=ItemCode,ItemName,SalesItem,Frozen",
                i => (string?)i["SalesItem"] == "tNO" ? $"{item} is not a sales item."
                    : (string?)i["Frozen"] == "tYES" ? $"{item} is inactive."
                    : null,
                notFoundOrRejected: $"No item {item}.",
                cancellationToken,
                describe: i => (string?)i["ItemName"]));
        }

        checks.Add(await CheckAsync(
            $"Warehouse {codes.Warehouse}",
            $"Warehouses({Key(codes.Warehouse)})?$select=WarehouseCode,WarehouseName",
            _ => null,
            notFoundOrRejected: $"No warehouse {codes.Warehouse}.",
            cancellationToken,
            describe: w => (string?)w["WarehouseName"]));

        checks.Add(await CheckAsync(
            $"Tax code {codes.TaxCode}",
            $"VatGroups({Key(codes.TaxCode)})?$select=Code,Name,Inactive",
            t => (string?)t["Inactive"] == "tYES" ? $"{codes.TaxCode} is inactive." : null,
            notFoundOrRejected: $"No tax code {codes.TaxCode}.",
            cancellationToken,
            describe: t => (string?)t["Name"]));

        return checks;
    }

    private async Task<PreflightCheck> CheckAsync(
        string name,
        string path,
        Func<JsonObject, string?> problem,
        string notFoundOrRejected,
        CancellationToken cancellationToken,
        Func<JsonObject, string?>? describe = null)
    {
        try
        {
            var entity = await _client.GetAsync<JsonObject>(path, cancellationToken);
            var issue = problem(entity);
            return issue is null
                ? new PreflightCheck(name, true, describe?.Invoke(entity) ?? "OK")
                : new PreflightCheck(name, false, issue);
        }
        catch (ServiceLayerException ex) when (ex.Kind is ServiceLayerFailureKind.NotFound or ServiceLayerFailureKind.Rejected)
        {
            return new PreflightCheck(name, false, $"{notFoundOrRejected} (SAP: {ex.Message})");
        }
        catch (ServiceLayerException ex)
        {
            return new PreflightCheck(name, false, ex.Message);
        }
    }

    /// <summary>An OData string key: quoted, with quotes doubled and the result URL-escaped.</summary>
    private static string Key(string code) => Uri.EscapeDataString($"'{code.Trim().Replace("'", "''", StringComparison.Ordinal)}'");

    /// <summary>Reads <c>--customer</c>, <c>--items</c> (comma separated), <c>--warehouse</c> and <c>--tax-code</c>.</summary>
    public static PreflightCodes CodesFrom(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var sample = PreflightCodes.SampleOrder;
        var items = configuration["items"]?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new PreflightCodes(
            configuration["customer"] is { Length: > 0 } c ? c.Trim() : sample.Customer,
            items is { Length: > 0 } ? items : sample.Items,
            configuration["warehouse"] is { Length: > 0 } w ? w.Trim() : sample.Warehouse,
            configuration["tax-code"] is { Length: > 0 } t ? t.Trim() : sample.TaxCode);
    }

    /// <summary>Runs the checks for every company configured on this connector and prints a plain report. Returns the exit code.</summary>
    public static async Task<int> RunForAllCompaniesAsync(ServiceLayerClientFactory clients, PreflightCodes codes, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(output);
        var companies = clients.CompanyDbs.ToList();
        if (companies.Count == 0)
        {
            await output.WriteLineAsync("No SAP company is configured under Connector:Companies.");
            return 1;
        }

        var allPassed = true;
        foreach (var companyDb in companies)
        {
            await output.WriteLineAsync();
            await output.WriteLineAsync($"Checking SAP company {companyDb} (read only, nothing is posted)");
            foreach (var check in await new SapPreflight(clients.For(companyDb)).RunAsync(codes, cancellationToken))
            {
                allPassed &= check.Passed;
                await output.WriteLineAsync($"  {(check.Passed ? "PASS" : "FAIL")}  {check.Name}: {check.Detail}");
            }
        }

        await output.WriteLineAsync();
        await output.WriteLineAsync(allPassed ? "Ready: YeaFlow can post a test sales order with these codes." : "Not ready yet: fix the FAIL lines above and run the check again.");
        return allPassed ? 0 : 1;
    }
}
