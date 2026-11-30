using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.FileProviders;

namespace YeaFlow.Api.Infrastructure;

/// <summary>
/// Adds the optional, git-ignored <c>appsettings.{Environment}.local.json</c> straight after
/// <c>appsettings.{Environment}.json</c>, so a developer can point this machine at their own SAP test company without
/// editing tracked files. User secrets, environment variables and the command line still override it, and passwords
/// belong in those, not in the file.
/// </summary>
public static class LocalSettings
{
    public static string FileName(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return $"appsettings.{environment.EnvironmentName}.local.json";
    }

    public static void Add(IConfigurationBuilder configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var environmentFile = $"appsettings.{environment.EnvironmentName}.json";
        var index = -1;
        for (var i = 0; i < configuration.Sources.Count; i++)
        {
            if (configuration.Sources[i] is JsonConfigurationSource json && string.Equals(json.Path, environmentFile, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
            }
        }

        var local = new JsonConfigurationSource
        {
            Path = FileName(environment),
            Optional = true,
            ReloadOnChange = false,
            FileProvider = (index >= 0 ? ((JsonConfigurationSource)configuration.Sources[index]).FileProvider : null)
                ?? new PhysicalFileProvider(environment.ContentRootPath),
        };

        if (index < 0)
        {
            configuration.Sources.Add(local);
        }
        else
        {
            configuration.Sources.Insert(index + 1, local);
        }
    }
}
