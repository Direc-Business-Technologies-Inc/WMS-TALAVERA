namespace Mobile.MAUI.Services;

/// <summary>Bounds response consumption independently of timeouts and server headers.</summary>
public sealed record AppUpdateLimits(int ManifestBytes = 256 * 1024, long ApkBytes = 512L * 1024 * 1024);
