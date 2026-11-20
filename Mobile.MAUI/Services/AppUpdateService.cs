using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Mobile.MAUI.Services;

public sealed record AppRelease(string Version, long VersionCode, string ApkUrl, string Sha256, string ReleaseNotes);

public interface IAppUpdatePlatform
{
    long InstalledCode { get; }
    string InstalledVersion { get; }
    string CacheDirectory { get; }
    void RecordCheck(string outcome);
    void Install(string path, AppRelease release);
}

/// <summary>Inert until an operator explicitly checks, downloads, or installs.</summary>
public sealed class AppUpdateService(HttpClient client, IAppUpdatePlatform platform, string manifestUrl, AppUpdateLimits? limits = null)
{
    private readonly AppUpdateLimits sizeLimits = limits ?? new AppUpdateLimits();
    private readonly SemaphoreSlim operation = new(1, 1);
    private AppRelease? verifiedRelease;
    private string? verifiedPath;
    public string InstalledVersion => platform.InstalledVersion;
    // Local metadata only; installation always rehashes the file, including after reopening the UI.
    public AppRelease? DownloadedRelease => verifiedRelease is { } release &&
        release.VersionCode > platform.InstalledCode && verifiedPath != null && File.Exists(verifiedPath)
            ? release : null;

    private static void ValidateLength(HttpResponseMessage response, long limit, string artifact)
    {
        if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));
        if (response.Content.Headers.ContentLength > limit)
            throw new InvalidDataException($"The {artifact} exceeds the supported size ({limit:N0} bytes).");
    }

    private static async Task CopyBoundedAsync(Stream input, Stream output, long limit, string artifact,
        long? contentLength, IProgress<double?>? progress, CancellationToken token)
    {
        var buffer = new byte[81920];
        long total = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, token)) > 0)
        {
            if (count > limit - total)
                throw new InvalidDataException($"The {artifact} exceeds the supported size ({limit:N0} bytes).");
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            total += count;
            progress?.Report(contentLength is > 0 ? 100d * total / contentLength.Value : null);
        }
    }

    public static Uri ValidateUrl(string url, Uri? site = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !string.IsNullOrEmpty(uri.UserInfo) || (site != null && uri.Authority != site.Authority))
            throw new InvalidDataException("Updates require an HTTPS URL on the configured update site.");
        return uri;
    }

    public static void ValidateRelease(AppRelease release, Uri site)
    {
        if (string.IsNullOrWhiteSpace(release.Version) || release.VersionCode <= 0 ||
            release.ReleaseNotes is null || release.Sha256 is null || release.Sha256.Length != 64 || !release.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("The release manifest contains invalid version or SHA-256 metadata.");
        var apk = ValidateUrl(release.ApkUrl, site);
        if (!apk.AbsolutePath.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The release URL must identify a versioned APK.");
    }

    private async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken token)
    {
        // Automatic redirects are disabled on the dedicated client. Validate every hop.
        for (var hop = 0; hop < 6; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location == null) throw new InvalidDataException("Update redirect has no destination.");
                uri = ValidateUrl(new Uri(uri, location).AbsoluteUri, ValidateUrl(manifestUrl));
                continue;
            }
            try { response.EnsureSuccessStatusCode(); return response; }
            catch { response.Dispose(); throw; }
        }
        throw new InvalidDataException("Too many update redirects.");
    }

    public async Task<AppRelease?> CheckAsync(CancellationToken token = default)
    {
        if (!await operation.WaitAsync(0, token)) throw new InvalidOperationException("An update operation is already running.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var site = ValidateUrl(manifestUrl);
            using var response = await GetAsync(site, timeout.Token);
            ValidateLength(response, sizeLimits.ManifestBytes, "release manifest");
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var manifest = new MemoryStream();
            await CopyBoundedAsync(input, manifest, sizeLimits.ManifestBytes, "release manifest", null, null, timeout.Token);
            manifest.Position = 0;
            var release = await JsonSerializer.DeserializeAsync<AppRelease>(manifest,
                new JsonSerializerOptions(JsonSerializerDefaults.Web), timeout.Token)
                ?? throw new InvalidDataException("The release manifest is empty.");
            ValidateRelease(release, site);
            var available = release.VersionCode > platform.InstalledCode;
            platform.RecordCheck(available ? "Available" : "UpToDate");
            return available ? release : null;
        }
        catch { platform.RecordCheck("CheckFailed"); throw; }
        finally { operation.Release(); }
    }

    public async Task DownloadAsync(AppRelease release, IProgress<double?> progress, CancellationToken token)
    {
        if (!await operation.WaitAsync(0, token)) throw new InvalidOperationException("An update operation is already running.");
        string? path = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        try
        {
            ValidateRelease(release, ValidateUrl(manifestUrl));
            if (release.VersionCode <= platform.InstalledCode) throw new InvalidOperationException("This build is already installed.");
            verifiedRelease = null;
            if (verifiedPath != null) File.Delete(verifiedPath);
            verifiedPath = null;
            Directory.CreateDirectory(platform.CacheDirectory);
            path = Path.Combine(platform.CacheDirectory, "update.apk");
            using var response = await GetAsync(ValidateUrl(release.ApkUrl), timeout.Token);
            ValidateLength(response, sizeLimits.ApkBytes, "APK");
            await using (var input = await response.Content.ReadAsStreamAsync(timeout.Token))
            await using (var output = File.Create(path))
            {
                await CopyBoundedAsync(input, output, sizeLimits.ApkBytes, "APK",
                    response.Content.Headers.ContentLength, progress, timeout.Token);
            }
            await VerifyAsync(path, release, timeout.Token);
            verifiedPath = path;
            verifiedRelease = release;
            path = null;
        }
        finally
        {
            try { if (path != null) File.Delete(path); }
            finally { operation.Release(); }
        }
    }

    public static async Task VerifyAsync(string path, AppRelease release, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
        if (!hash.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("APK integrity check failed. Download the update again.");
    }

    public async Task InstallAsync()
    {
        if (!await operation.WaitAsync(0)) throw new InvalidOperationException("An update operation is already running.");
        try
        {
            if (verifiedPath == null || verifiedRelease == null) throw new InvalidOperationException("Download the update first.");
            if (verifiedRelease.VersionCode <= platform.InstalledCode)
                throw new InvalidOperationException("This update is already installed. Check for updates again.");
            try { await VerifyAsync(verifiedPath, verifiedRelease, CancellationToken.None); }
            catch { File.Delete(verifiedPath); verifiedPath = null; verifiedRelease = null; throw; }
            platform.Install(verifiedPath, verifiedRelease);
        }
        finally { operation.Release(); }
    }
}
