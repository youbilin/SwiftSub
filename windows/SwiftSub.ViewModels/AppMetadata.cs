using System.Reflection;

namespace SwiftSub.ViewModels;

/// <summary>
/// Centralized application version metadata derived from assembly attributes
/// (<c>Directory.Build.props</c>) so UI chrome, engine boot options, and update checks never drift.
/// </summary>
public static class AppMetadata
{
    public static string Version { get; } = ResolveVersion();

    public static string VersionTag => $"v{Version}";

    private static string ResolveVersion()
    {
        var assembly = typeof(AppMetadata).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plusIndex = informational.IndexOf('+', StringComparison.Ordinal);
            return plusIndex > 0 ? informational[..plusIndex] : informational;
        }

        var version = assembly.GetName().Version;
        return version is not null ? $"{version.Major}.{version.Minor}.{version.Build}" : "2.0.3";
    }
}
