using Android.Content;
using Mobile.MAUI.Services;

namespace Mobile.MAUI.Platforms.Android;

public sealed class ApkInstaller : IAppUpdatePlatform
{
    public long InstalledCode => long.Parse(AppInfo.Current.BuildString, System.Globalization.CultureInfo.InvariantCulture);
    public string InstalledVersion => $"{AppInfo.Current.VersionString} ({InstalledCode})";
    public string CacheDirectory => Path.Combine(FileSystem.CacheDirectory, "ota");
    public static event Action? Returned;
    public static void NotifyReturn() => Returned?.Invoke();

    public void RecordCheck(string outcome)
    {
        Preferences.Default.Set("ota.check.outcome", outcome);
        Preferences.Default.Set("ota.check.utc", DateTimeOffset.UtcNow.ToString("O"));
    }

    public string? ConsumeCompletion()
    {
        var target = Preferences.Default.Get("ota.pending.code", 0L);
        if (target == 0) return null;
        var version = Preferences.Default.Get("ota.pending.version", "");
        Preferences.Default.Remove("ota.pending.code");
        Preferences.Default.Remove("ota.pending.version");
        return InstalledCode >= target ? $"Update installed: {InstalledVersion}." : $"Installation of {version} was not completed. You can retry Install or dismiss this message.";
    }

    public void Install(string path, AppRelease release)
    {
        var activity = Platform.CurrentActivity ?? throw new InvalidOperationException("No active Android window.");
        if (!OperatingSystem.IsAndroidVersionAtLeast(26) &&
            global::Android.Provider.Settings.Secure.GetInt(activity.ContentResolver, "install_non_market_apps", 0) == 0)
        {
            activity.StartActivity(new Intent(global::Android.Provider.Settings.ActionSecuritySettings));
            return;
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(26) && !activity.PackageManager!.CanRequestPackageInstalls())
        {
            activity.StartActivity(new Intent(global::Android.Provider.Settings.ActionManageUnknownAppSources,
                global::Android.Net.Uri.Parse("package:" + activity.PackageName)));
            return;
        }
        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(activity, activity.PackageName + ".ota.files", new Java.IO.File(path));
        var intent = new Intent(Intent.ActionView);
        intent.SetDataAndType(uri, "application/vnd.android.package-archive");
        intent.AddFlags(ActivityFlags.GrantReadUriPermission);
        Preferences.Default.Set("ota.pending.code", release.VersionCode);
        Preferences.Default.Set("ota.pending.version", release.Version);
        try { activity.StartActivity(intent); }
        catch
        {
            Preferences.Default.Remove("ota.pending.code");
            Preferences.Default.Remove("ota.pending.version");
            throw;
        }
    }
}
