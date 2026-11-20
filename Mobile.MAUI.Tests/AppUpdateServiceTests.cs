using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mobile.MAUI.Services;
using Xunit;

namespace Mobile.MAUI.Tests;

public sealed class AppUpdateServiceTests : IDisposable
{
    private readonly FakePlatform platform = new();
    private static readonly byte[] Apk = [1, 2, 3, 4];
    private static AppRelease Release(long code = 2) => new("1.0.2", code,
        "https://updates.example/android/apk/2.apk", Convert.ToHexString(SHA256.HashData(Apk)), "Release notes");
    private AppUpdateService Service(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send, AppUpdateLimits? limits = null)
        => new(new HttpClient(new Handler(send)), platform, "https://updates.example/android/latest.json", limits);

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(10, true)]
    public async Task Only_newer_numeric_codes_are_available(long code, bool available)
    {
        var calls = 0;
        var service = Service((request, _) =>
        {
            calls++;
            Assert.True(request.Headers.CacheControl!.NoCache);
            // A legacy Mandatory field must have no effect on eligibility or enforcement.
            var release = Release(code);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
            {
                release.Version, release.VersionCode, release.ApkUrl, release.Sha256, release.ReleaseNotes, Mandatory = true
            }) });
        });
        Assert.Equal(0, calls);
        Assert.Equal(available, await service.CheckAsync() != null);
        Assert.Equal(1, calls);
        Assert.Equal(available ? "Available" : "UpToDate", platform.Outcome);
    }

    [Fact]
    public async Task Installed_code_is_rechecked_before_installer_handoff()
    {
        var service = Service((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Apk) }));
        await service.DownloadAsync(Release(), new Progress<double?>(), default);
        platform.InstalledCode = 3;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallAsync());
        Assert.Equal(0, platform.Installs);
    }

    [Fact]
    public async Task Failure_is_recorded_and_does_not_prevent_explicit_retry()
    {
        var calls = 0;
        var service = Service((_, _) => Task.FromResult(new HttpResponseMessage(++calls == 1 ? HttpStatusCode.NotFound : HttpStatusCode.OK)
        { Content = JsonContent.Create(Release()) }));
        await Assert.ThrowsAsync<HttpRequestException>(() => service.CheckAsync());
        Assert.Equal("CheckFailed", platform.Outcome);
        Assert.NotNull(await service.CheckAsync());
    }

    [Fact]
    public async Task Concurrent_operations_do_not_duplicate_network_requests()
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var service = Service((_, _) => { calls++; return response.Task; });
        var check = service.CheckAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckAsync());
        Assert.Equal(1, calls);
        response.SetResult(new(HttpStatusCode.OK) { Content = JsonContent.Create(Release()) });
        await check;
    }

    [Theory]
    [InlineData("http://updates.example/apk/2.apk")]
    [InlineData("https://other.example/apk/2.apk")]
    public async Task Insecure_or_offsite_redirect_is_rejected_before_following(string destination)
    {
        var calls = 0;
        var service = Service((_, _) =>
        {
            calls++;
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri(destination);
            return Task.FromResult(response);
        });
        await Assert.ThrowsAsync<InvalidDataException>(() => service.CheckAsync());
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Download_verifies_and_install_rechecks_for_tampering()
    {
        var service = Service((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Apk) }));
        await service.DownloadAsync(Release(), new Progress<double?>(), default);
        await service.InstallAsync();
        Assert.Equal(1, platform.Installs);
        await File.WriteAllBytesAsync(Path.Combine(platform.CacheDirectory, "update.apk"), [9]);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.InstallAsync());
        Assert.Equal(1, platform.Installs);
        Assert.Empty(Directory.GetFiles(platform.CacheDirectory));
    }

    [Fact]
    public async Task Hash_mismatch_discards_file_and_retry_succeeds()
    {
        var service = Service((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Apk) }));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(Release() with { Sha256 = new string('0', 64) }, new Progress<double?>(), default));
        Assert.Empty(Directory.GetFiles(platform.CacheDirectory));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallAsync());
        await service.DownloadAsync(Release(), new Progress<double?>(), default);
        await service.InstallAsync();
        Assert.Equal(1, platform.Installs);
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task Malformed_manifest_is_never_up_to_date(string json)
    {
        var service = Service((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) }));
        await Assert.ThrowsAnyAsync<Exception>(() => service.CheckAsync());
        Assert.Equal("CheckFailed", platform.Outcome);
    }

    [Fact]
    public async Task Cancellation_discards_partial_download_and_releases_guard()
    {
        using var cancellation = new CancellationTokenSource();
        var partialObserved = false;
        var calls = 0;
        var service = Service((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = ++calls == 1
                ? new StreamContent(new CancellingStream(cancellation, () =>
                {
                    // More than the FileStream buffer has actually reached disk before cancellation.
                    Assert.Equal(81920L, new System.IO.FileInfo(Path.Combine(platform.CacheDirectory, "update.apk")).Length);
                    partialObserved = true;
                }))
                : new ByteArrayContent(Apk)
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DownloadAsync(Release(), new Progress<double?>(), cancellation.Token));
        Assert.True(partialObserved);
        Assert.Empty(Directory.GetFiles(platform.CacheDirectory));
        Assert.Null(service.DownloadedRelease);
        // A successful operation, rather than an ambiguous exception, proves the guard was released.
        await service.DownloadAsync(Release(), new Progress<double?>(), CancellationToken.None);
        await service.InstallAsync();
        Assert.Equal(2, calls);
        Assert.Equal(1, platform.Installs);
    }

    [Fact]
    public async Task Verified_download_remains_available_locally_after_failed_manual_check()
    {
        var offline = false;
        var calls = 0;
        var service = Service((_, _) =>
        {
            calls++;
            if (offline) throw new HttpRequestException("Offline");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Apk) });
        });
        Assert.Null(service.DownloadedRelease);
        await service.DownloadAsync(Release(), new Progress<double?>(), default);
        offline = true;
        Assert.Equal(Release(), service.DownloadedRelease);
        await Assert.ThrowsAsync<HttpRequestException>(() => service.CheckAsync());
        Assert.Equal(Release(), service.DownloadedRelease);
        var callsBeforeReopen = calls;
        // New homepage instances read this singleton state; reopening/installing must need no network.
        Assert.Equal(Release(), service.DownloadedRelease);
        await service.InstallAsync();
        Assert.Equal(callsBeforeReopen, calls);
        Assert.Equal(1, platform.Installs);
    }

    [Fact]
    public async Task Download_readiness_excludes_evicted_files_and_already_installed_targets()
    {
        var service = Service((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Apk) }));
        await service.DownloadAsync(Release(), new Progress<double?>(), default);
        Assert.NotNull(service.DownloadedRelease);
        platform.InstalledCode = 2;
        Assert.Null(service.DownloadedRelease);
        platform.InstalledCode = 1;
        File.Delete(Path.Combine(platform.CacheDirectory, "update.apk"));
        Assert.Null(service.DownloadedRelease);
    }

    [Theory]
    [InlineData("header")]
    [InlineData("unknown")]
    [InlineData("underreported")]
    public async Task Oversized_manifest_is_rejected_and_explicit_retry_succeeds(string lengthMode)
    {
        var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Release()));
        var calls = 0;
        var body = new TestResponseStream(new byte[json.Length + 1]);
        var service = Service((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = ++calls == 1 ? ContentWithLength(body, lengthMode, json.Length + 1) : new ByteArrayContent(json)
        }), new AppUpdateLimits(json.Length, Apk.Length));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => service.CheckAsync());
        Assert.Contains("exceeds the supported size", error.Message);
        Assert.Equal("CheckFailed", platform.Outcome);
        Assert.Equal(lengthMode == "header" ? 0 : 1, body.Reads);
        Assert.NotNull(await service.CheckAsync()); // Exact-limit manifest succeeds; guard is released.
    }

    [Theory]
    [InlineData("header")]
    [InlineData("unknown")]
    [InlineData("underreported")]
    public async Task Oversized_apk_is_removed_and_explicit_retry_succeeds(string lengthMode)
    {
        var calls = 0;
        var body = new TestResponseStream(new byte[Apk.Length + 1]);
        var service = Service((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = ++calls == 1 ? ContentWithLength(body, lengthMode, Apk.Length + 1) : new ByteArrayContent(Apk)
        }), new AppUpdateLimits(1024, Apk.Length));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(Release(), new Progress<double?>(), default));
        Assert.Contains("exceeds the supported size", error.Message);
        Assert.Null(service.DownloadedRelease);
        Assert.Empty(Directory.GetFiles(platform.CacheDirectory));
        Assert.Equal(lengthMode == "header" ? 0 : 1, body.Reads);
        await service.DownloadAsync(Release(), new Progress<double?>(), default); // Exact-limit APK succeeds.
        await service.InstallAsync();
        Assert.Equal(1, platform.Installs);
    }

    [Fact]
    public async Task Apk_size_limit_is_cumulative_and_removes_bytes_written_before_overflow()
    {
        var body = new TestResponseStream(new byte[81921]);
        var service = Service((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = ContentWithLength(body, "unknown", 81921) }), new AppUpdateLimits(1024, 81920));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(Release(), new Progress<double?>(), default));
        Assert.Equal(2, body.Reads); // First 80 KiB fits, next byte crosses the limit.
        Assert.Empty(Directory.GetFiles(platform.CacheDirectory));
        Assert.Null(service.DownloadedRelease);
    }

    private static HttpContent ContentWithLength(Stream body, string mode, long actualLength)
    {
        var content = new StreamContent(body);
        content.Headers.ContentLength = mode switch { "header" => actualLength, "underreported" => 1, _ => null };
        return content;
    }

    public void Dispose()
    {
        if (Directory.Exists(platform.CacheDirectory)) Directory.Delete(platform.CacheDirectory, true);
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class FakePlatform : IAppUpdatePlatform
    {
        public long InstalledCode { get; set; } = 1;
        public string InstalledVersion => "1.0.1 (1)";
        public string CacheDirectory { get; } = Path.Combine(Path.GetTempPath(), "ota-tests-" + Guid.NewGuid());
        public string? Outcome { get; private set; }
        public int Installs { get; private set; }
        public void RecordCheck(string outcome) => Outcome = outcome;
        public void Install(string path, AppRelease release) => Installs++;
    }

    private sealed class CancellingStream(CancellationTokenSource cancellation, Action onPartialWritten) : MemoryStream(new byte[81921])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position > 0)
            {
                onPartialWritten();
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
            }
            return base.ReadAsync(buffer, token);
        }
    }

    private sealed class TestResponseStream(byte[] bytes) : MemoryStream(bytes)
    {
        // Prevent StreamContent from deriving Content-Length, as with a chunked HTTP response.
        public override bool CanSeek => false;
        public int Reads { get; private set; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            Reads++;
            return base.ReadAsync(buffer, token);
        }
    }
}
