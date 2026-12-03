using Microsoft.Extensions.Configuration;
using Xunit;

internal static class GoogleRoutesTestConfiguration
{
    public static bool HasApiKey =>
        !string.IsNullOrWhiteSpace(Build()["GoogleMaps:ApiKey"]);

    public static IConfigurationRoot Build()
    {
        var repositoryRoot = FindRepositoryRoot();
        return new ConfigurationBuilder()
            .SetBasePath(repositoryRoot)
            .AddJsonFile(
                Path.Combine("TimeEstimationAPI", "appsettings.json"),
                optional: false,
                reloadOnChange: false)
            .AddInMemoryCollection(ReadDotEnv(Path.Combine(repositoryRoot, "ml-service", ".env")))
            .AddEnvironmentVariables()
            .Build();
    }

    private static Dictionary<string, string?> ReadDotEnv(string path)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
            return values;

        foreach (var rawLine in File.ReadLines(path))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            if (line.StartsWith("export ", StringComparison.Ordinal))
                line = line["export ".Length..].TrimStart();

            var separator = line.IndexOf('=');
            if (separator <= 0)
                continue;

            var key = line[..separator].Trim().Replace("__", ":", StringComparison.Ordinal);
            var value = line[(separator + 1)..].Trim();
            if (value.Length >= 2 &&
                ((value[0] == '"' && value[^1] == '"') ||
                 (value[0] == '\'' && value[^1] == '\'')))
            {
                value = value[1..^1];
            }

            values[key] = value;
        }

        return values;
    }

    private static string FindRepositoryRoot()
    {
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "ml-service", ".env.example")))
                    return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate the repository root containing ml-service\\.env.example.");
    }
}

internal sealed class GoogleRoutesFactAttribute : FactAttribute
{
    public GoogleRoutesFactAttribute()
    {
        if (!GoogleRoutesTestConfiguration.HasApiKey)
            Skip = "Set GoogleMaps__ApiKey in ml-service\\.env or the environment to run the Google Routes live test.";
    }
}
