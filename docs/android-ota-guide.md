# Android OTA — setup, release and operator guide

**Documented:** November 20, 2026  
**Application:** TLV-WMS / `Mobile.MAUI`  
**Audience:** Developers, release operators, IIS administrators and pilot support

This guide consolidates the implemented OTA feature and our company's internal,
private-IP pilot setup. **`192.168.2.33:8806` is our own remote IIS test server,
not the client's server and not a client production address.** The user reported
a successful OTA update during this internal pilot; download
speed remains an observation to investigate, not a diagnosed issue. Additional
devices, Android versions and interruption scenarios still require validation.

For the shorter environment-independent checklist, see
[Android OTA release runbook](android-ota-release.md).
For an actual client installation, follow the separate
[client IIS deployment guide](android-ota-client-deployment.md); do not reuse our
internal URL or pilot certificate as the client's production configuration.

## Contents

1. [Feature and architecture](#1-feature-and-architecture)
2. [Pilot environment and folder layout](#2-pilot-environment-and-folder-layout)
3. [IIS setup](#3-iis-setup)
4. [Certificate creation, binding and Android trust](#4-certificate-creation-binding-and-android-trust)
5. [Versioning and signing](#5-versioning-and-signing)
6. [Baseline installation](#6-baseline-installation)
7. [Build and publish an OTA release](#7-build-and-publish-an-ota-release)
8. [Operator installation flow](#8-operator-installation-flow)
9. [Interruptions and current limitations](#9-interruptions-and-current-limitations)
10. [Troubleshooting](#10-troubleshooting)
11. [Recovery, renewal and production considerations](#11-recovery-renewal-and-production-considerations)
12. [Implementation map and validation](#12-implementation-map-and-validation)
13. [Deploying to the client's IIS](#13-deploying-to-the-clients-iis)

## 1. Feature and architecture

OTA lets an operator install a newer signed Android APK without uninstalling WMS.

- **Check for updates is on the login page**, beneath the installed version/build
  label. No sign-in is required. From the initial not-authorized screen, tap Login
  to reach the credential form. The action was originally on the authenticated
  homepage and was moved during the pilot.
- Checks and downloads are explicit and optional. Later/dismissal does not gate
  login or warehouse work. Unknown legacy `Mandatory` fields are ignored.
- Launch, ordinary resume, navigation, reconnection and endpoint edits do not
  discover updates. Local pending-install checks do not fetch a manifest.
- Non-Android targets omit the update action.
- The update URL is embedded during build, separately from operational endpoint
  settings. Changing the API endpoint does not change the update URL.

```text
Developer / release operator
  Build signed APK → generate latest.json → publish APK first, manifest last
                                           │
                                           ▼
                                  IIS static release files
                                           ▲
                                           │ HTTPS
Operator → login → Check → Download → SHA-256 verification → Install
                                                              │
                                                              ▼
                                               Android installation confirmation
                                                              │
                                                              ▼
                                          Local installed-version confirmation
```

**IIS does not install or execute the APK.** It serves static files. Android
performs the installation on each device. By contrast, publishing an API replaces
software running on the server; devices simply call the updated API.

There are three distinct checks:

| Check | Purpose |
|---|---|
| HTTPS certificate | Authenticate the update endpoint and protect transport |
| Manifest SHA-256 | Detect an APK that differs from the selected release artifact |
| Android APK signing identity | Permit a compatible in-place update of the installed app |

The manifest's hash is not a substitute for HTTPS authentication. The IIS TLS
certificate is also separate from the APK signing key; do not interchange them.

## 2. Pilot environment and folder layout

This section describes **our internal testing environment only**. Client IP/DNS,
site, port, physical directory, TLS trust and release channel must be configured
separately, as explained in the client deployment guide.

| Item | Pilot value |
|---|---|
| Development repository | `C:\DBTI\Projects\WMS_TALAVERA` |
| Local release staging | `C:\DBTI\Projects\TLV_OTA` |
| Our internal remote IIS server IP | `192.168.2.33` |
| IIS site | `TLV_APK_TEST` |
| Site physical root | `C:\Projects\TLV_APK_TEST` |
| HTTPS port | `8806` |
| Fixed manifest URL | `https://192.168.2.33:8806/Pilot/latest.json` |
| APK URL pattern | `https://192.168.2.33:8806/Pilot/apk/<unique-release>.apk` |
| Our internal test operational API | `http://192.168.2.33:8528` |
| Actual inspected Android package | `com.wmsmobile.appname` |

Development workstation:

```text
C:\DBTI\Projects\TLV_OTA\
  wms-ota-pilot.cer
  wms-1.3.7.apk
  wms-1.3.8.apk
  latest.json
```

Our internal IIS server:

```text
C:\Projects\TLV_APK_TEST\
  Pilot\
    web.config
    latest.json
    apk\
      wms-1.3.7.apk
      wms-1.3.8.apk
```

Keep prior APKs; add a uniquely named file for each new release. Windows Explorer
may hide extensions: confirm `latest.json`, `web.config` and `.apk` have exactly
the intended extensions, rather than `.json.txt` or doubled `.apk` suffixes.

`Pilot` can be an ordinary directory; no separate IIS application is needed.
The `web.config` belongs **inside Pilot**, because its relative `location path="apk"`
must apply to `/Pilot/apk/`. Keep release storage separate from API publish output
so future API deployments cannot erase releases.

## 3. IIS setup

Perform these steps on the IIS server:

These values reproduce the internal test site; substitute the client's approved
values only after following [the client deployment guide](android-ota-client-deployment.md).

1. Install/enable IIS **Static Content** support.
2. Point `TLV_APK_TEST` at `C:\Projects\TLV_APK_TEST`.
3. Configure the HTTPS binding for IP `192.168.2.33`, port `8806`, with the dedicated
   pilot certificate described below. IP-based access does not need a hostname-only
   SNI binding.
4. Allow inbound TCP 8806 from the intended device network. Confirm routing through
   warehouse Wi-Fi/VPN; the private address is not reachable from arbitrary mobile
   data networks.
5. Enable **Anonymous Authentication** for release files. Grant the configured
   serving identity NTFS Read/Read & Execute; give write access only to the
   deployment account. Do not require API login or client certificates.
6. Disable **Directory Browsing** and client write/WebDAV access.
7. Copy [the template](../deploy/android-updates/web.config) to
   `C:\Projects\TLV_APK_TEST\Pilot\web.config`.
8. At **site → SSL Settings**, enable **Require SSL**, set client certificates to
   **Ignore**, and Apply. Apply at server/site configuration level with administrator
   assistance if the SSL section is locked. The current template does not set
   `<access sslFlags="Ssl" />` inside the folder configuration.

The template configures:

| Setting | Expected behavior |
|---|---|
| `.json` | `application/json` |
| `.apk` | `application/vnd.android.package-archive` |
| Manifest caching | No-cache/revalidation |
| Relative `apk/` caching | Public, immutable, one-year max-age |
| Request methods | GET and HEAD only |
| Directory browsing | Disabled |

If a reverse proxy/CDN is present, it must preserve correct paths, MIME and cache
behavior. Update redirects must stay HTTPS and on the configured host/port.

## 4. Certificate creation, binding and Android trust

### Why a new certificate was necessary

The original `WMSvc-SHA2` certificate did not contain a SAN identifying the pilot
IP. Selecting another certificate named `MyCert` did not establish either correct
IP identity or Android trust. The working HTTP API on port 8528 never performed
TLS certificate validation, so its accessibility did not prove HTTPS would work.

For this URL, the certificate needs **IP Address SAN `192.168.2.33`**, not just
that IP in its Common Name. It also needs explicit trust because it is self-signed.
Chrome's Advanced → Proceed exception does not carry over to WMS. Windows saying
“This certificate is OK” does not establish Android app trust.

### Creation command used on the IIS server

The pilot certificate has already been created. The following records the setup;
**do not rerun it casually**: a newly generated certificate has a different key and
thumbprint and is not automatically trusted by already installed pilot builds.

Run in elevated Windows PowerShell for a new setup only:

```powershell
$cert = New-SelfSignedCertificate `
  -Subject "CN=WMS-OTA-PILOT" `
  -FriendlyName "WMS-OTA-PILOT" `
  -TextExtension @("2.5.29.17={text}IPAddress=192.168.2.33") `
  -CertStoreLocation "Cert:\LocalMachine\My" `
  -KeyAlgorithm RSA `
  -KeyLength 2048 `
  -HashAlgorithm SHA256 `
  -KeyUsage DigitalSignature, KeyEncipherment `
  -Type SSLServerAuthentication `
  -NotAfter (Get-Date).AddYears(1)

$cert | Format-List Subject, Issuer, Thumbprint, NotAfter
$cert.Extensions |
  Where-Object { $_.Oid.Value -eq "2.5.29.17" } |
  ForEach-Object { $_.Format($true) }

Export-Certificate -Cert $cert -FilePath "C:\WMS-OTA-PILOT.cer"
```

Only the public `.cer` was transferred to the development workstation:

```text
C:\DBTI\Projects\TLV_OTA\wms-ota-pilot.cer
```

The private key remains on the IIS server. Do not put server private keys, `.pfx`
files, APK signing keystores or passwords into the repository or IIS release tree.

### Binding and known certificate identity

IIS → `TLV_APK_TEST` → Bindings → HTTPS :8806 → Edit → select **WMS-OTA-PILOT**.
Modify only the intended binding; preserve certificates used by other sites.

| Property | Existing pilot certificate |
|---|---|
| Subject / Issuer | `CN=WMS-OTA-PILOT` |
| IP SAN | `192.168.2.33` |
| SHA-1 thumbprint | `AEE35F2D11C65835CBE80915056FA3FA3C846BDC` |
| SHA-256 fingerprint | `21B38712A542121428BCAC33A579DFC258FBDDDECC3B2C9AACC2EA90238FD219` |
| Expiry | November 20, 2027 |

### Implemented Android trust

```text
Mobile.MAUI/Platforms/Android/
  AndroidManifest.xml
  Resources/
    raw/wms_ota_pilot.pem
    xml/network_security_config.xml
```

The PEM contains the same public certificate as the exported DER `.cer`. Both
Debug and Release builds include it. The manifest references:

```xml
android:networkSecurityConfig="@xml/network_security_config"
```

The implemented network security configuration is:

```xml
<?xml version="1.0" encoding="utf-8"?>
<network-security-config>
    <base-config cleartextTrafficPermitted="true">
        <trust-anchors>
            <certificates src="system" />
        </trust-anchors>
    </base-config>
    <domain-config cleartextTrafficPermitted="true">
        <domain includeSubdomains="false">192.168.2.33</domain>
        <trust-anchors>
            <certificates src="system" />
            <certificates src="@raw/wms_ota_pilot" />
        </trust-anchors>
    </domain-config>
</network-security-config>
```

Additional trust is host-scoped, **not port-scoped**. Other hosts retain system-only
trust. Cleartext remains allowed to preserve existing operational HTTP endpoints,
including `192.168.2.33:8528`; `AppUpdateService` separately rejects HTTP for OTA.
No accept-all TLS callback or general trust of Android user-installed CAs was added.
The configuration does not change Chrome's trust store, so Chrome may still warn.

### Verify exported, bundled and bound certificates match

On the development workstation, from the repository root:

```powershell
certutil -dump C:\DBTI\Projects\TLV_OTA\wms-ota-pilot.cer
certutil -dump .\Mobile.MAUI\Platforms\Android\Resources\raw\wms_ota_pilot.pem
```

Compare **Cert Hash(sha1)** with the value above, ignoring case/spaces. Also compare
**Cert Hash(sha256)** if desired. SHA-1 here is Windows's certificate identifier,
not the certificate's signature algorithm; the signature uses SHA-256/RSA.

On IIS, inspect the certificate actually selected under **Bindings → Edit → View
→ Details → Thumbprint**. Merely finding a certificate in the Windows store does
not prove it is bound. Inspect the certificate presented by a fresh HTTPS browser
connection to the exact pilot URL as an additional check of the served identity.

Do not compare `Get-FileHash` of the PEM text with the certificate thumbprint:
PEM and DER file bytes differ even though they contain the same certificate.
`Get-FileHash -Algorithm SHA256` is appropriate for APK artifact verification.

## 5. Versioning and signing

Set these in `Mobile.MAUI/Mobile.MAUI.csproj`:

```xml
<ApplicationDisplayVersion>1.3.8</ApplicationDisplayVersion>
<ApplicationVersion>3</ApplicationVersion>
```

| Field | Role |
|---|---|
| ApplicationDisplayVersion | Human-readable label displayed to operators |
| ApplicationVersion | Numeric Android build code used for OTA comparison |

Increasing only the display version does not offer an update. Manually increase
the build code above installed fleet codes for every release; there is no automatic
increment. Filenames do not change internal APK metadata.

Pilot progression used during testing:

| APK | Version / code | Distribution |
|---|---|---|
| Original installed build | `1.3.6 / 1` | Already installed |
| New certificate-trusting baseline | `1.3.7 / 2` | Manually install over original |
| OTA target example | `1.3.8 / 3` | Download/install through OTA |

Use the same compatible APK signing identity and package for baseline and update.
The actual inspected package is `com.wmsmobile.appname`; the csproj ApplicationId
differs, so verify built artifacts and do not change package identity for OTA.

## 6. Baseline installation

One-time manual/managed distribution is necessary for devices whose installed APK
lacks OTA or the pilot certificate trust. Publishing a manifest cannot add code or
trust resources to an old binary.

1. Ensure the certificate is bound and the trust resources are present.
2. Choose a baseline code above the device's installed code.
3. Publish using the command in the next section and the existing secure APK
   signing configuration.
4. Transfer and **install** the new signed baseline over the old app; do not merely
   download it. Normally no uninstall is needed and existing app data is preserved.
5. Open the login form and confirm the expected version/build and update button.
6. Tap Check for updates. If the manifest advertises the installed code, expect
   **You're up to date**; this still proves the app fetched and parsed the manifest.
7. Confirm normal API login/scanning/warehouse operations remain functional.

Do not uninstall to work around signing conflicts without investigating: uninstall
can remove local data. A signature conflict requires a compatible signed APK.

## 7. Build and publish an OTA release

All build/manifest commands below run on the **development workstation** from:

```text
C:\DBTI\Projects\WMS_TALAVERA
```

Prerequisites: .NET 9 MAUI Android tooling, Android SDK/build tools, the existing
release-signing setup, and an existing staging directory `C:\DBTI\Projects\TLV_OTA`.

### A. Increase the version/code and publish

For the example target, use `1.3.8` / code `3`, then:

```powershell
dotnet publish Mobile.MAUI/Mobile.MAUI.csproj `
  -f net9.0-android `
  -c Release `
  -p:AndroidPackageFormats=apk `
  -p:OtaManifestUrl=https://192.168.2.33:8806/Pilot/latest.json
```

Apply the site's existing secure signing configuration too. This command alone
does not specify your production keystore or guarantee a production signing key.
Do not mix debug and release signing identities.

The pilot's publish output has been:

```text
Mobile.MAUI\bin\Release\net9.0-android\publish\com.wmsmobile.appname-Signed.apk
```

Copy the **freshly generated signed APK**, not an older staging copy, to:

```text
C:\DBTI\Projects\TLV_OTA\wms-1.3.8.apk
```

Keep baseline and target artifacts separate. The embedded `OtaManifestUrl` is
fixed for this build; API settings cannot change it. A different channel URL needs
an appropriately configured replacement build.

### B. Generate latest.json from that exact artifact

```powershell
.\scripts\New-AndroidReleaseManifest.ps1 `
  -ApkPath 'C:\DBTI\Projects\TLV_OTA\wms-1.3.8.apk' `
  -ApkUrl 'https://192.168.2.33:8806/Pilot/apk/wms-1.3.8.apk' `
  -ReleaseNotes 'Pilot OTA test: upgrade from build 2 to build 3.' `
  -OutputPath 'C:\DBTI\Projects\TLV_OTA\latest.json' `
  -AaptPath 'C:\Program Files (x86)\Android\android-sdk\build-tools\35.0.0\aapt.exe'
```

Adjust SDK/artifact paths if necessary. The script uses `aapt dump badging` for
version/code and computes SHA-256 from the exact APK. It does not increment versions,
sign APKs, upload files or include a Mandatory flag.

The result has this shape (hash placeholder is illustrative only):

```json
{
  "Version": "1.3.8",
  "VersionCode": 3,
  "ApkUrl": "https://192.168.2.33:8806/Pilot/apk/wms-1.3.8.apk",
  "Sha256": "<64 hexadecimal characters generated from the APK>",
  "ReleaseNotes": "Pilot OTA test: upgrade from build 2 to build 3."
}
```

Do not publish the placeholder. Check the generated code is higher than the
baseline and the URL matches the file you will upload. APK URLs must be absolute
HTTPS URLs ending in `.apk` on the manifest's host/port. The pilot's previous
`1.3.7` manifest contained code `2`; that correctly offers nothing to baseline code 2.

### C. Upload APK first, manifest last

1. Copy `wms-1.3.8.apk` to the IIS server:
   `C:\Projects\TLV_APK_TEST\Pilot\apk\wms-1.3.8.apk`.
2. Verify the server copy's hash matches the generated manifest. On either machine
   with the corresponding APK path:

   ```powershell
   Get-FileHash -LiteralPath 'C:\DBTI\Projects\TLV_OTA\wms-1.3.8.apk' -Algorithm SHA256
   ```

   On IIS use `C:\Projects\TLV_APK_TEST\Pilot\apk\wms-1.3.8.apk` instead.
3. Copy the manifest using a temporary filename, then atomically replace
   `Pilot\latest.json` on the same IIS volume, using tooling that supports atomic
   replacement. Retain a backup. Avoid deleting the old manifest first or streaming
   an overwrite directly to the live filename while devices may be reading.
4. Do not overwrite a previously published immutable APK name.

No API deployment/restart is required. Generating the manifest before uploading is
fine; publication order must still be APK first and manifest last.

### D. Validate and announce

Where the workstation trusts the pilot certificate, inspect headers with:

```powershell
curl.exe -I https://192.168.2.33:8806/Pilot/latest.json
curl.exe -I https://192.168.2.33:8806/Pilot/apk/wms-1.3.8.apk
```

Expect HTTP 200, correct MIME and cache policies. Do not use `-k` to claim trust is
working. A workstation/browser has its own trust store; app-specific Android trust
does not change it. HEAD proves neither full-file integrity nor Android installation.

Pilot the actual app update, verify the installed code and operational workflows,
then announce: **Login page → Check for updates → Download update → Install →
confirm Android installation**. Keep the device online, screen awake and WMS visible
during the foreground download.

## 8. Operator installation flow

1. Open WMS; tap Login if the initial screen says not authorized.
2. Read the version/build label, then tap **Check for updates**.
3. Outcomes: up to date, newer release available, or unable to check. Check failure
   is never reported as up to date. Review release notes and choose Download or Later.
4. Tap **Download update**. Progress is shown; Cancel discards a normal partial
   transfer. SHA-256 is verified after transfer before Install becomes available.
5. A completed verified download can be dismissed and reopened via **Review
   downloaded update** during the same process, without another network request.
6. Tap **Install**. The file is rehashed before hand-off.
7. If Android opens settings, enable installation from WMS, return and tap Install
   again. Android 24–25 uses global unknown sources/security settings; Android 26+
   uses per-app permission. Returning never automatically installs.
8. Confirm the update in Android's installer. It normally updates in place without
   uninstalling. Do not manually install the target APK when testing the OTA path.
9. Reopen WMS if needed. On login-page initialization/return, local installed code
   >= pending target reports success; otherwise installation is not completed.
10. Check again: after successful upgrade to the advertised build, expect up to date.

The pending target survives process death, but verified-download readiness does
not. Completion reporting clears the handled marker. No reliable installer-decline
result is assumed, and launching the installer is not counted as success.

## 9. Interruptions and current limitations

Downloads are foreground, full-file, restart-from-zero operations. No Android
foreground service, persistent download manager, automatic retry, byte-range
resume or wake lock is implemented.

| Event | Current behavior / recovery |
|---|---|
| Operator taps Cancel | Cancellation requested; normal cleanup removes the partial file; retry from zero |
| Wi-Fi disconnects / transfer fails | May fail promptly or wait for network error/deadline; cleanup on normal failure; reconnect and explicitly retry |
| Incomplete response ends normally | SHA-256 mismatch prevents installation and removes the file |
| Screen locks/times out | May continue initially; Android can suspend network/process execution; background completion is not guaranteed |
| Android Home / switch apps | Download may continue while process and component survive; Android may suspend/kill it |
| Navigate away from login inside WMS | Disposing the update component requests cancellation; normal cleanup removes partial content |
| Device powers off / force-stop / process killed | Transfer stops; cleanup cannot execute; a partial cache file may remain, but it is not installable/verified; next download overwrites it |
| App restarts after interruption | Explicit check/download required; starts from zero |
| Verified download deferred, process alive | Review downloaded update reopens it locally; hash checked again before installation |
| Cache evicted or process dies after download | Fresh explicit check/download required; no persistent download readiness |
| Installer cancelled | Installed code remains below target; report not completed on login return; explicit retry if cached state survives |

Limits: manifest **256 KiB**, APK **512 MiB**, check deadline **30 seconds**, download
deadline **15 minutes**. Both advertised length and cumulative body bytes are
bounded. The dedicated HTTP client's 100-second timeout can also limit the request
phase before response headers; the linked download token bounds body transfer.

The old installed app stays intact during download; only Android's confirmed
installation replaces it. Download cancellation/error cleanup has no reason to
uninstall the app. A power failure during Android installation is OS-managed and
should not be described as an application-guaranteed recovery scenario.

For slow downloads, record APK size, elapsed time, device model and whether the
delay is during transfer or final hashing. Compare controlled network conditions
and server throughput. The user reported slowness; its cause has not been measured.

## 10. Troubleshooting

| Symptom | Interpretation / next action |
|---|---|
| Button missing before login | Older build or initial unauthorized screen; tap Login; updated login form shows version/build and Android update action |
| HTTP 500.19 / `0x80070021` / `<access sslFlags="Ssl" />` | Locked IIS SSL configuration; enforce Require SSL at site level and remove the folder-level locked access entry; keep other settings |
| Another 500.19 | Read Config Error/Source; check duplicate inherited entries, other locked sections or malformed web.config; do not change APK versions to fix IIS |
| Root URL 403.14 | Directory browsing disabled/no default document; request `/Pilot/latest.json` instead |
| File URL 404 / wrong content | Check IIS physical path, filename/extensions, MIME mapping and publication completion |
| Browser works only after Advanced → Proceed | Browser bypass does not establish WMS trust; inspect served certificate, IP SAN and bundled trust |
| WMS “Connection failure” | Transport failure, not version comparison; check bound certificate, trust, network, device clock and inner Android exception |
| You're up to date | Advertised code <= installed code; changing only display version or filename does not trigger an update |
| Hash mismatch | Manifest and APK differ, transfer incomplete or artifact changed; regenerate from exact signed APK and republish in correct order |
| Permission/settings loop | Ensure device policy allows WMS to request installation and tap Install again after settings |
| Package/signature conflict | Wrong signing identity/package or incompatible artifact; use a compatible signed build; do not immediately uninstall |
| Download timed out | Network/server throughput may not complete within deadline; reconnect, measure and retry from zero |
| Older manifest seen | Verify file replaced at correct path and no proxy cache overrides no-cache policy |

View detailed IIS errors locally on the server. Keep detailed errors local-only;
there is no need to expose them to every remote client. A full `iisreset` is not
normally necessary for a static manifest/web.config edit.

If TLS/network failures persist, connect the pilot device through ADB:

```powershell
adb logcat -v time
```

Tap Retry check and inspect `SSLHandshakeException`, `CertPathValidatorException`,
trust-anchor/hostname errors, `ConnectException` or timeouts. Capture the relevant
exception without sharing credentials/tokens. Generic Connection failure alone
does not identify the exact cause.

## 11. Recovery, renewal and production considerations

- Restoring an older manifest changes **future advertised releases**, not installed
  APKs. It does not downgrade devices. Repair a bad installed release with a
  higher-code APK signed by the same compatible key.
- Keep old immutable APKs, manifest backups and secure signing-key backups.
- The self-signed pilot certificate expires November 20, 2027. Recreating it with
  the same name/IP produces a different certificate; existing builds will not
  automatically trust the replacement. Plan trust overlap and distribute new
  builds before switching the server certificate. Managed CA/server-certificate
  renewal is generally easier than direct self-signed certificate rotation.
- The pilot trust is currently part of Android builds, including Release. Review
  the configuration before distributing to other environments; it is not an
  automatically disabled development override.
- A client-owned hostname and publicly trusted certificate can avoid custom app
  CA trust. Internal DNS can resolve it to a private server; public exposure is not
  required when the selected certificate-issuance method permits that setup.
- Sophos WAF/reverse proxy can terminate HTTPS if supported/configured with a
  matching trusted frontend certificate. Firewall/NAT/VPN alone does not repair
  certificate identity/trust. Keep any backend connection appropriately protected.
- A hostname/channel/IP change affects the embedded manifest URL and potentially
  certificate trust. Plan an app migration; changing operational API settings
  will not migrate OTA. Manifest/APK redirects must remain on the configured authority.
- HTTP operational API transport remains a separate existing deployment concern;
  permitting it does not relax the OTA service's HTTPS requirement.

## 12. Implementation map and validation

Paths below are relative to `Mobile.MAUI/` unless noted:

| File | Responsibility |
|---|---|
| `Components/Pages/Login/Login.razor` | Version/build label and pre-login update component outside credential form |
| `Components/Reusables/AppUpdateAction.razor` | Optional check/download/install UI, cancellation and restored cached state |
| `Services/AppUpdateService.cs` | Single-operation guard, manifest validation, HTTPS redirects, bounded download and SHA-256 checks |
| `Services/AppUpdateLimits.cs` | Manifest/APK response bounds |
| `Services/AppUpdateConfiguration.cs` | Build-embedded fixed manifest URL |
| `Services/Extensions.cs` | Android singleton registration and separate redirect-disabled HTTP client |
| `Platforms/Android/ApkInstaller.cs` | Runtime package authority, permissions, installer hand-off and local completion |
| `Platforms/Android/MainActivity.cs` | Local resume notification only |
| `Platforms/Android/Resources/xml/ota_file_paths.xml` | Narrow cache exposure for FileProvider |
| `Platforms/Android/Resources/xml/network_security_config.xml` | Host-specific pilot certificate trust, preserved HTTP compatibility |
| `Platforms/Android/Resources/raw/wms_ota_pilot.pem` | Public pilot certificate |
| `../scripts/New-AndroidReleaseManifest.ps1` | Exact APK metadata/hash to manifest |
| `../deploy/android-updates/web.config` | Static IIS MIME/cache/request settings; SSL enforcement configured at site level |
| `../Mobile.MAUI.Tests/AppUpdateServiceTests.cs` | Linked production updater tests |

Local diagnostics use non-secret Preferences keys `ota.check.outcome` and
`ota.check.utc`; pending installation uses `ota.pending.code` and
`ota.pending.version`. There is no fleet adoption dashboard or background telemetry.

Review follow-ups already implemented: restored verified-download access after
dismissal/navigation, header/body size bounds, and a cancellation test proving
80 KiB reached disk before cleanup followed by a successful retry.

Commands for maintainers:

```powershell
dotnet test Mobile.MAUI.Tests/Mobile.MAUI.Tests.csproj
dotnet build Mobile.MAUI/Mobile.MAUI.csproj -f net9.0-android
dotnet build
```

Most recent implementation validation in this session: **38 mobile tests passed**,
Android and root solution builds passed, and built-APK inspection confirmed the
manifest reference, compiled network configuration and matching public certificate.
Run builds sequentially if they share outputs. This documentation-only update does
not constitute a new device/network test. The pilot operator subsequently reported
the update working; retain an explicit acceptance record for fleet rollout.

Record device/OS, current/target code, timestamp and results for:

- Zero automatic OTA traffic on launch/resume/navigation/reconnection/endpoint edits.
- Newer/equal/lower codes, malformed manifest/offline/TLS failures, retry and Later.
- Valid download, progress/cancel, interruption, oversized response, missing APK,
  wrong hash and insecure/offsite redirect rejection.
- Review downloaded update after dismissal, settings return, installer cancellation,
  successful same-key upgrade and process restart/local pending-target reporting.
- Screen-off/app-switch/Wi-Fi-loss behavior without assuming background guarantees.
- IIS MIME/cache/SSL/ACL settings and APK-first publication.
- Preserved login, API/token behavior, scanner and safe transaction workflows.

Specification history and implementation notes:
[OTA spec](../.opencode/specs/2026-10-19-android-ota-update/requirements.md) and
[implementation review](../.opencode/specs/2026-10-19-android-ota-update/implementation.md).

## 13. Deploying to the client's IIS

Use [Client IIS deployment — internal pilot to client release](android-ota-client-deployment.md)
for the complete sequence. The existing `192.168.2.33:8806` setup is our own remote
internal test site; the client's devices must not accidentally keep checking it.

At minimum, configure the client's static IIS site/certificate and publish a
client-specific APK using its `OtaManifestUrl`. Regenerate `latest.json` with a
client-site `ApkUrl`. The current Android pilot trust is also explicitly embedded
in source: remove our internal pilot trust for a system-trusted client endpoint,
or replace it with host-scoped client certificate/CA trust when required. Changing
only the manifest URL does not change the bundled TLS trust configuration.

The client guide includes the change matrix, IIS layout and settings, certificate
choices, exact build/manifest command patterns, baseline distribution, migration
from an existing fixed URL, validation and repeat-release checklist. This
documentation does not switch the current working build away from the internal
pilot; no client address/certificate has been provided yet.
