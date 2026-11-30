using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using YeaFlow.SapConnector;

namespace YeaFlow.UnitTests.Connector;

public sealed class LocalSettingsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("yf-local-settings-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void LocalFile_OverridesEnvironmentFile_ButNotLaterSources()
    {
        File.WriteAllText(Path.Combine(_dir, "appsettings.Development.json"), """{"Connector":{"SimulateSap":true,"Companies":[{"CompanyDb":"SBO_DEMO_KE","Password":"simulated"}]}}""");
        File.WriteAllText(Path.Combine(_dir, "appsettings.Development.local.json"), """{"Connector":{"SimulateSap":false,"Companies":[{"CompanyDb":"SBO_YEASOFT_TEST"}]}}""");
        var environment = new FakeEnvironment(_dir);
        var builder = new ConfigurationBuilder()
            .SetFileProvider(new PhysicalFileProvider(_dir))
            .AddJsonFile("appsettings.Development.json", optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Connector:Companies:0:Password"] = "from-user-secrets" });

        LocalSettings.Add(builder, environment);
        var config = builder.Build();

        Assert.Equal("False", config["Connector:SimulateSap"]);
        Assert.Equal("SBO_YEASOFT_TEST", config["Connector:Companies:0:CompanyDb"]);
        Assert.Equal("from-user-secrets", config["Connector:Companies:0:Password"]);
    }

    [Fact]
    public void MissingLocalFile_IsFine()
    {
        var builder = new ConfigurationBuilder();
        LocalSettings.Add(builder, new FakeEnvironment(_dir));
        Assert.Null(builder.Build()["Connector:SimulateSap"]);
    }

    private sealed class FakeEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";

        public string ApplicationName { get; set; } = "YeaFlow.SapConnector";

        public string ContentRootPath { get; set; } = root;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
