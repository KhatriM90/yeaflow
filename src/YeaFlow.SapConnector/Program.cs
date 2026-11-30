using System.Globalization;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Serilog;
using YeaFlow.SapConnector;
using YeaFlow.SapConnector.Relay;
using YeaFlow.SapConnector.ServiceLayer;
using YeaFlow.SapConnector.Simulation;

// "--check-sap" runs a read-only readiness check against the configured SAP company and exits (see SapPreflight).
const string CheckSapSwitch = "--check-sap";
var checkSap = args.Contains(CheckSapSwitch, StringComparer.OrdinalIgnoreCase);
var builder = Host.CreateApplicationBuilder(args.Where(a => !string.Equals(a, CheckSapSwitch, StringComparison.OrdinalIgnoreCase)).ToArray());

// Optional, git-ignored machine settings (appsettings.Development.local.json) for pointing at a real SAP test company.
LocalSettings.Add(builder.Configuration, builder.Environment);

// Runs as a Windows service next to SAP; console host elsewhere.
builder.Services.AddWindowsService(o => o.ServiceName = "YeaFlow SAP Connector");
builder.Services.AddSerilog((_, cfg) => cfg.ReadFrom.Configuration(builder.Configuration).WriteTo.Console(formatProvider: CultureInfo.InvariantCulture));

builder.Services
    .AddOptions<ConnectorOptions>()
    .Bind(builder.Configuration.GetSection(ConnectorOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

var simulateSap = builder.Configuration.GetValue<bool>($"{ConnectorOptions.SectionName}:{nameof(ConnectorOptions.SimulateSap)}");
if (simulateSap && !builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException("Connector:SimulateSap is for local demos only and cannot be used outside the Development environment.");
}

var serviceLayer = builder.Services.AddHttpClient(ServiceLayerClientFactory.HttpClientName);
if (simulateSap)
{
    // One simulator per process so posted documents can be found again by reconciliation.
    var simulator = new SimulatedServiceLayer();
    serviceLayer.ConfigurePrimaryHttpMessageHandler(() => simulator).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
}
else
{
    var pinnedCertificates = builder.Configuration
        .GetSection($"{ConnectorOptions.SectionName}:{nameof(ConnectorOptions.TrustedServiceLayerCertificates)}")
        .Get<string[]>() ?? [];
    serviceLayer.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        // Sessions are carried explicitly per request; a shared cookie jar would mix sessions.
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),

        // Service Layer ships with a self-signed certificate: trust it only by its pinned thumbprint.
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                ServiceLayerCertificatePolicy.IsTrusted(certificate as X509Certificate2, errors, pinnedCertificates),
        },
    });
}

// Outbound only (D-007); the long-poll waits up to 20 s, so allow comfortably more.
builder.Services.AddHttpClient(RelayClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<RelayClient>();
builder.Services.AddSingleton<CommandExecutor>();
builder.Services.AddHostedService<RelayWorker>();
builder.Services.AddSingleton<ServiceLayerClientFactory>();
builder.Services.AddHostedService<ConnectorWorker>();

if (checkSap)
{
    if (simulateSap)
    {
        Console.WriteLine("Connector:SimulateSap is on, so there is no real SAP to check. Set it to false in appsettings.Development.local.json.");
        return 2;
    }

    using var host = builder.Build();
    return await SapPreflight.RunForAllCompaniesAsync(
        host.Services.GetRequiredService<ServiceLayerClientFactory>(),
        SapPreflight.CodesFrom(builder.Configuration),
        Console.Out,
        CancellationToken.None);
}

await builder.Build().RunAsync();
return 0;
