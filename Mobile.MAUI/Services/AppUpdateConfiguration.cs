using System.Reflection;

namespace Mobile.MAUI.Services;

public static class AppUpdateConfiguration
{
    // Build configuration is deliberately independent of operational endpoint settings.
    public static string ManifestUrl => typeof(AppUpdateConfiguration).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "OtaManifestUrl")?.Value ?? "";
}
