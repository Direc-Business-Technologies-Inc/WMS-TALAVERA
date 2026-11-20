# Android OTA release runbook

For the complete guide using **our internal remote IIS** `192.168.2.33:8806` pilot, including
certificate creation, IIS troubleshooting, release commands and interruption
behavior, see [Android OTA — setup, release and operator guide](android-ota-guide.md).

That server is **not the client's IIS**. For a new client installation, use
[Client IIS deployment — internal pilot to client release](android-ota-client-deployment.md)
for the separate site, certificate/trust, client build URL and baseline rollout.

## Configuration and prerequisites

OTA is optional and starts only from **login page → Check for updates**. Launch,
resume, reconnection, navigation and API endpoint edits never discover updates.
No sign-in is required. The login page shows the installed display version and
build number below the Login button. From the initial “not authorized” screen,
tap **Login** to reach this form. Non-Android builds omit the update action.

## What happens on the device

1. **Launch / ordinary resume:** no release request. If the operator previously
   launched the Android installer, the next login-page access/return compares the
   locally installed version code with the persisted pending target. Only that
   comparison can report success.
2. **Check for updates:** a 30-second bounded HTTPS manifest request compares
   numeric version codes. Equal/lower codes report up to date; a higher code shows
   release notes and an optional download. Failure offers retry/dismissal and
   does not block warehouse work.
3. **Download update:** a separate request streams into private cache, shows
   progress, and supports Cancel. The manifest is limited to **256 KiB** and the
   APK to **512 MiB**, checked against both Content-Length and actual bytes read.
   The download deadline is 15 minutes. Oversized, interrupted, cancelled or
   hash-mismatched downloads are rejected and partial files are removed.
4. **Later / navigation:** a verified download stays in the singleton service
   during the current app process. **Review downloaded update** reopens it without
   any network request, including after returning to the login page or a failed
   manual check. Install hashes the file again. Android may evict cache files;
   missing files require a new download. This is not cross-process download resume:
   after process death a fresh explicit check/download is required.
5. **Install:** Android 7 checks global unknown sources; Android 8+ checks this
   app's installation permission. If disabled, settings opens. The operator must
   return and tap Install again. A verified content URI is passed to Android's
   installer, where the operator confirms. No silent installation occurs.
6. **Return:** installed code at/above the pending target means installed;
   otherwise the app reports not completed. The result check is local, never an
   automatic manifest fetch. Cancellation leaves WMS usable.

## External configuration checklist

Before building the first OTA-capable release, the deployment owner must supply:

| Setting / asset | Where it is configured |
|---|---|
| Production manifest URL | Build command/CI variable `OtaManifestUrl`, e.g. `https://updates.CLIENT/android/latest.json` |
| Staging manifest URL | Separate pilot build's `OtaManifestUrl`, with isolated IIS storage |
| Update DNS and HTTPS certificate | DNS, server certificate store, and IIS HTTPS binding; hostname and full certificate chain must be trusted by the Android app/device |
| Device access | Warehouse Wi-Fi/VPN routing, DNS, firewall TCP 443 and any proxy rules; no interactive web login on artifact URLs |
| Existing signing identity | Secure signing workstation/CI keystore, alias and credentials matching installed production APKs |
| Persistent storage and publication account | IIS physical path outside API publish output, read-only serving ACLs, separate deployment write access |
| Installation permission | Device policy permits updates from WMS; operator enables unknown sources for WMS when prompted |

The fixed URL is embedded in the APK: API endpoint settings cannot change it.
Use a stable hostname/path. A pilot APK points at staging until it is replaced by
an appropriately versioned production-configured APK. Keep the same signing key
and package identity across both. The built package has been verified as
`com.wmsmobile.appname`; confirm every release artifact instead of relying on the
different csproj ApplicationId value.

Devices running a version without this updater need a **one-time manual/managed
installation of an OTA-capable, same-key build**. Publishing a manifest cannot add
the updater to an old binary. Existing APKs built without `OtaManifestUrl` likewise
need a correctly configured replacement build.

Use a publicly trusted certificate or a managed certificate chain trusted by the
app's Android trust configuration. Merely installing a user CA certificate may not
make it trusted by a modern Android app. Do not bypass certificate validation.

## Build configuration

### Current private-IP pilot certificate

Our internal pilot at `https://192.168.2.33:8806/Pilot/latest.json` uses a dedicated
self-signed certificate. Its public certificate is bundled as
`Mobile.MAUI/Platforms/Android/Resources/raw/wms_ota_pilot.pem` and referenced by
`Resources/xml/network_security_config.xml` through AndroidManifest.xml.

- Subject/issuer: `CN=WMS-OTA-PILOT`.
- IP SAN: `192.168.2.33`.
- SHA-1 certificate thumbprint: `AEE35F2D11C65835CBE80915056FA3FA3C846BDC`.
- SHA-256 certificate fingerprint: `21B38712A542121428BCAC33A579DFC258FBDDDECC3B2C9AACC2EA90238FD219`.
- Expiry: November 20, 2027; confirm device date/time and certificate validity.
- The resource contains no private key. The PEM is the same certificate as the
  exported DER `.cer`, represented as Base64 text.

The pilot certificate is trusted only for host `192.168.2.33`, along with normal
system roots. Other hosts retain system-only certificate trust. Android's host rule
does not distinguish ports: this trust applies across ports on that IP. Existing
cleartext permissions are preserved, including the operational HTTP API on port
8528; the updater itself rejects HTTP and insecure redirects. No accept-all TLS
callback or user-CA trust was added. This pilot trust is bundled in Release as well
as Debug builds; review/remove it or replace it with the production trust setup
before distributing a build for a different environment.

To verify the resource from the repository root:

```powershell
certutil -dump .\Mobile.MAUI\Platforms\Android\Resources\raw\wms_ota_pilot.pem
certutil -dump C:\DBTI\Projects\TLV_OTA\wms-ota-pilot.cer
```

Compare **Cert Hash(sha1)** from both with the IIS binding certificate's **Details
→ Thumbprint**. Ignore spaces/case. This is the certificate thumbprint, not a hash
of the PEM text file (DER and PEM file hashes differ). SHA-1 is used here only as
the Windows certificate identifier; the certificate signature is SHA-256/RSA.
For stronger identification, also compare **Cert Hash(sha256)** above.

On the IIS server, select `TLV_APK_TEST → Bindings → HTTPS :8806 → Edit → View` and
confirm **WMS-OTA-PILOT** with the matching thumbprint is actually bound. A matching
certificate in the Windows store alone does not prove it is being served. Its
private key stays on the IIS server. Chrome may still warn on the self-signed site
because this app-specific trust does not modify Chrome's trust store.

The baseline must be rebuilt and manually installed for this trust configuration
to take effect. The initial pilot used `1.3.7` / code `2` when the device had
`1.3.6` / code `1`; keep the same APK signing identity. Use the pilot manifest URL
during publish. An explicit check against a matching code-2 manifest reports
up to date. The next test target was `1.3.8` / code `3` with the same trust
configuration. For every target, regenerate its manifest and publish APK first,
manifest last. Verify Check → Download → Install on the actual device. Desktop packaging
checks do not prove the device connection succeeds.

Replacing/renewing this directly trusted self-signed certificate requires planning
an updated trust resource and redistributing an appropriately signed build before
the old certificate expires. Do not replace the server certificate unexpectedly
and assume existing apps will trust it.

Use .NET 9 MAUI, Android SDK/build tools (`aapt.exe`), and the existing production
signing key. Increase `ApplicationVersion` in `Mobile.MAUI/Mobile.MAUI.csproj`
manually for **every** release; display version alone does not trigger updates.
Check the fleet's real installed codes before selecting the next code. The pilot
progressed from code 1 to baseline code 2, then a higher-code OTA target. Preserve
the installed package identity and signing key.

Supply the fixed URL during build/publish:

```powershell
dotnet publish Mobile.MAUI/Mobile.MAUI.csproj -f net9.0-android -c Release -p:AndroidPackageFormats=apk -p:OtaManifestUrl=https://updates.CLIENT/android/latest.json
```

Apply the site's existing signing configuration through its secure build process.
Use a separately built pilot APK with a staging manifest URL. Both manifest and
APK redirects must stay HTTPS and on the configured URL's authority (host/port).
The URL is embedded as assembly metadata, independent of operational API settings.
An unset URL produces a readable check failure; there is no guessed production URL.

## Standalone IIS site

1. Provision persistent release storage **outside** API deployment output, with
   separate staging and production directories/sites. Set a trusted HTTPS binding
   reachable from pilot/fleet devices. Install IIS Static Content support.
2. Allow anonymous read access only to the intended release directory; grant the
   site identity filesystem read permissions. Do not enable write/WebDAV or
   directory browsing. Do not put signing keys, source, logs or credentials here.
3. Copy `deploy/android-updates/web.config` to the release URL's physical root
   (`android\` in the example below). It maps
   JSON/APK MIME types, disables browsing, prevents stale manifest
   use, and gives `/apk` versioned files immutable caching.
4. Place `latest.json` beside that configuration and immutable, uniquely named APKs under `apk/`.
   Confirm actual response headers, TLS chain and MIME on a target device.
5. Enforce **Require SSL** in IIS site-level SSL Settings (client certificates:
   Ignore). The current template does not configure the locked folder-level
   `<access sslFlags="Ssl" />` section; site-level HTTPS enforcement is required.

Example IIS mapping (substitute the actual paths and hostname):

```text
IIS site: WMS Android Updates
Physical root: D:\WMS-Releases\Production
HTTPS binding: updates.CLIENT : 443, matching certificate (SNI if shared IP)

D:\WMS-Releases\Production\
  android\
    web.config
    latest.json
    apk\
      TLV-WMS-2.apk
```

In this mapping, copy `deploy/android-updates/web.config` into **`android\`**, the
release URL root, so its `location path="apk"` applies to `android/apk/`. Alternatively,
make `D:\WMS-Releases\Production\android` the IIS site root and omit `/android`
from both manifest/APK URLs. Do not mix the physical path and URL mapping.

In IIS Manager:

- **Authentication:** enable Anonymous Authentication for the release location;
  serve static files without WMS/API authentication. Give the configured anonymous
  identity NTFS Read/Read & Execute on the release directory. Keep write access
  limited to the publishing account.
- **SSL Settings / Bindings:** require HTTPS and bind the valid server certificate;
  client certificates should not be required for this flow.
- **MIME Types:** `.json` → `application/json`; `.apk` →
  `application/vnd.android.package-archive` (included in the template).
- **Directory Browsing:** disabled. Disable WebDAV/write handlers if installed;
  the template allows GET/HEAD only.
- **Caching:** manifest must return `Cache-Control: no-cache` (or a stricter policy);
  versioned APKs use public/immutable caching. Ensure a proxy/CDN does not override
  these settings. Clients also explicitly request revalidation.
- **Configuration delegation:** if copying the template causes HTTP 500.19, check
  whether its SSL/security sections are locked by the server administrator. Apply
  those settings at site/server level or delegate them for this specific site,
  then confirm effective configuration. Do not remove the HTTPS requirement as a
  workaround.

Validate from a workstation **and a warehouse device**. On Windows, for example:

```powershell
curl.exe -I https://updates.CLIENT/android/latest.json
curl.exe -I https://updates.CLIENT/android/apk/TLV-WMS-2.apk
```

Expect HTTP 200, the correct MIME types, manifest revalidation headers and APK
immutable headers. Then verify a full downloaded APK's SHA-256 against the
manifest and run the actual app's manual check/install pilot. HEAD alone does not
prove a full transfer or Android TLS/installation works.

No operational API routes, API deployment or authentication changes are involved.

## Generate and publish

Run one artifact-to-manifest command against the **exact signed APK** to upload:

```powershell
.\scripts\New-AndroidReleaseManifest.ps1 -ApkPath 'C:\releases\TLV-WMS-2-signed.apk' -ApkUrl 'https://updates.CLIENT/android/apk/TLV-WMS-2.apk' -ReleaseNotes 'Describe changes for operators.' -OutputPath 'C:\releases\latest.json' -AaptPath 'C:\Android\android-sdk\build-tools\35.0.0\aapt.exe'
```

The script extracts display version/code from APK metadata and calculates SHA-256
from its bytes. It omits `Mandatory`; legacy manifests containing that field are
ignored by the client. SHA-256 detects corruption; Android's APK signature check
is the installation trust boundary.

Upload the uniquely named APK **first**, verify its downloaded hash, then publish
`latest.json` **last**, using a temporary filename followed by a filesystem rename
on the IIS volume so readers never see partial JSON. Retain prior manifests and
APKs. Do not overwrite an existing versioned APK.

Pilot a same-key upgrade and confirm installed numeric code, manifest metadata,
downloaded hash, device HTTPS reachability and actual installation before fleet
announcement. Then announce:

> Open the WMS login page → Check for updates → review the release notes → Download
> update → Install → confirm Android installation. If Android asks for permission,
> allow this source, return to WMS and tap Install again. You may choose Later.

Android 24–25 uses the OS installer/global unknown-sources handling; Android 26+
uses per-app install permission. Settings return never automatically installs.
Installer hand-off never counts as success: on return or next login-page access,
the app compares the installed code locally with its persisted pending target.
After process death, use an explicit check/download to retry a cancelled install.

## Recovery

Restoring a prior `latest.json` changes future manual discovery only. It does not
downgrade an installed APK. Repair a defective installed build with a **higher-code,
same-key** APK. Adoption is managed through operator communication.

## Pilot acceptance record

The operator reported a successful OTA update after the private-IP certificate
trust setup. Record the remaining device/network/regression checks below before
fleet announcement; a successful single pilot does not cover every scenario.

Record device model/OS, package identity, current/target code, URL, timestamp and
result for each check before fleet announcement:

- Zero OTA traffic on cold launch, ordinary resume, navigation, reconnect and
  endpoint edits, including a launch with a pending target.
- Equal/lower/newer codes; legacy Mandatory true/false; Later; repeated rapid
  taps; offline, malformed JSON, timeout, TLS failure and retry.
- Progress/cancel, interrupted transfer, missing APK, wrong hash, HTTP URL and
  downgrade/offsite redirect rejection; no partial file or unverified installer.
- Permission disabled/enabled, explicit install after settings, installer cancel,
  same-key upgrade, process restart and truthful local completion.
- IIS cache/MIME/HTTPS/read-only behavior, APK-first publication, API deployment
  isolation; login/token refresh, scanner, endpoint settings/401 and transactions.

Local automated checks: `dotnet test Mobile.MAUI.Tests/Mobile.MAUI.Tests.csproj`
and `dotnet build Mobile.MAUI/Mobile.MAUI.csproj -f net9.0-android`. A desktop
build is not evidence of a successful device install.
