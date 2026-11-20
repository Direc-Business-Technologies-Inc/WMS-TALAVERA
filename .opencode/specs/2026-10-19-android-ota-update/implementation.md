# Implementation review — 2026-11-20

**Environment clarification:** `192.168.2.33:8806` / `TLV_APK_TEST` is our own
internal remote IIS pilot, not the client's IIS deployment. A client installation
requires its own hosting/endpoint and appropriate Android trust/build configuration;
see [client IIS deployment guide](../../../docs/android-ota-client-deployment.md).

## Latest placement revision — login-page access

**Pilot TLS follow-up:** Added the user's public `WMS-OTA-PILOT` certificate as
`Platforms/Android/Resources/raw/wms_ota_pilot.pem` and a manifest-referenced Android
network security configuration. The exported certificate matches the provided IIS
SHA-1 thumbprint `AEE35F2D11C65835CBE80915056FA3FA3C846BDC`, has IP SAN
`192.168.2.33`, and expires November 20, 2027. Additional trust is scoped to that
host; system trust is retained. Existing cleartext behavior is preserved for the
HTTP operational API on port 8528; AppUpdateService still requires HTTPS. No private
key or accept-all callback was added. Source version `1.3.7` / code `2` was already
set by the user and is preserved. Both pilot baseline and target must be rebuilt;
actual device TLS/installation validation remains pending. See the runbook for
thumbprint verification and certificate renewal implications.

Validation: Android build with the pilot `OtaManifestUrl` and root solution build
passed; all 38 mobile tests passed. Inspection of the built Android APK confirmed
the network security manifest reference, compiled host-only trust configuration,
preserved cleartext setting, bundled public certificate and matching SHA-1/SHA-256
fingerprints. This verifies packaging, not the remotely served IIS certificate or
an actual device TLS handshake.

At the user's request after installing the baseline APK, OTA controls were moved
from the authenticated homepage to `Components/Pages/Login/Login.razor`. They
appear below the Login button and an always-visible installed display version /
build number from MAUI `AppInfo`. The updater is outside `RadzenTemplateForm`,
so checks/download/install do not submit credentials or require authentication.
Login uses minimum height/padding so expanded update details can scroll. The
initial not-authorized screen still leads to the login form via its Login button.
Local pending-install reporting now occurs on login-page initialization/return;
ordinary launch/navigation still performs no OTA discovery. Historical homepage-
only references in this review are superseded by this revision.

The November 19 revision is the active plan: operator-initiated, optional updates.
Repository implementation is complete; live hosting/device acceptance remains open.

## Verified insertion points and decisions

- Homepage: `Mobile.MAUI/Components/Pages/ModulesNavigation/ModulesNavigation.razor`
  (`@page "/"`); embeds an Android-only Radzen action and dismissible inline panel.
  The panel leaves warehouse actions accessible. Homepage uses minimum height so
  expanded release notes/actions can scroll on small displays.
- DI: `Services/Extensions.cs`; Android-only singleton registration, inert
  construction, dedicated redirect-disabled HTTP client. `OtaManifestUrl` MSBuild
  property becomes assembly metadata; no actual client URL was supplied, so the
  deployment must set it. An unset URL fails only an explicit check.
- Platform: .NET 9 MAUI, Android minimum API 24. `AppInfo.Current.BuildString` is
  parsed numerically. Actual built APK inspection confirms version `1.3.6`, code
  `1`, package `com.wmsmobile.appname`, and non-exported provider authority
  `com.wmsmobile.appname.ota.files`. The csproj ApplicationId differs; identity
  was preserved and runtime authority is used rather than guessing from csproj.
- Lifecycle: `MainActivity.OnResume` sends a local notification. Only the homepage
  subscribes; it consumes a persisted pending target on initialization/return and
  compares the installed code. No lifecycle path fetches a manifest or installs.
  If process death occurs before returning, the next homepage reports completion;
  an explicit fresh check/download supports retry when in-memory state was lost.
- Unknown sources: API 24–25 checks the global setting and opens security settings;
  API 26+ checks per-app permission and opens that package's settings. Both require
  an explicit Install action on return. Install rehashes cached bytes each time.
- Manifest and APK redirect hops must remain trusted HTTPS on the configured
  authority. Legacy `Mandatory` is ignored by JSON deserialization.
- Existing `Mobile.MAUI.Tests` links the real updater service for transport,
  comparison, cancellation, single-flight and integrity tests; no new test project.

## Task disposition

| Task | Disposition |
|---|---|
| 1.1 insertion points | Complete; actual package/provider verified in built APK |
| 1.2 IIS | Config template/runbook provided; actual URLs, server configuration and device reachability pending |
| 2.1 checks | Implemented; explicit only, numeric comparison, outcome/time preferences, HTTPS, single-flight |
| 2.2 downloads | Implemented; progress, cancellation, hash verification, cleanup and install-time revalidation |
| 3.1 homepage | Implemented; optional result/actions, retry/dismissal, no Router gate |
| 3.2 installer | Implemented; runtime FileProvider authority, permission settings, pending target/local completion; device acceptance pending |
| 4.1 publishing | Script, IIS template and `docs/android-ota-release.md`; script exercised against built APK |
| 4.2 validation | Automated checks below; live device/network/IIS and operational regression pilot pending |

## Automated validation

- `dotnet test Mobile.MAUI.Tests/Mobile.MAUI.Tests.csproj -v quiet`: 38 passed,
  zero failed (includes existing packing workflow regressions).
- `dotnet build Mobile.MAUI/Mobile.MAUI.csproj -f net9.0-android`: succeeded.
- Root `dotnet build`: succeeded. Existing repository warnings remain.
- `aapt dump xmltree` verified built APK identity, minimum SDK 24, version metadata,
  install permission, provider authority, read grants and non-exported setting.
- Manifest generator executed on the debug signed APK into an external temporary
  file, extracting version/code/hash; this was tooling validation, not publication.
- `git diff --check`: passed.

The first concurrent build attempt collided on shared outputs; sequential builds
resolved it. No production APK was published and no device install is claimed.
Use the runbook's pilot acceptance record before fleet announcement, including
permission settings, cancellation, same-key upgrade, process restart, zero automatic
traffic and operational regression checks. Keep production signing identity and
manually increase version code above the fleet maximum.

Per user instruction: continue on `feat/ota-update`, leave changes uncommitted,
and defer the Graphify update.

## Code review follow-up

All three review findings have been addressed:

1. **Deferred download readiness:** the singleton service exposes locally available
   verified release metadata. Homepage instances restore it, and **Review downloaded
   update** reopens a dismissed panel without network traffic. Explicit checks,
   including failed checks, do not erase readiness. Install still rehashes bytes;
   missing cache files and already-installed targets do not appear ready. This is
   current-process retention, not cross-process download resume.
2. **Response bounds:** defaults in `Services/AppUpdateLimits.cs` are 256 KiB for
   manifests and 512 MiB for APKs. Both advertised Content-Length and cumulative
   streamed bytes are checked. The manifest is bounded before deserialization;
   oversized APKs are removed through the normal failed-download cleanup path.
3. **Cancellation evidence:** the test observes 80 KiB written to disk before
   cancelling, checks file removal/readiness, then successfully downloads and
   installs on a fresh token to prove the guard was released.

Added coverage includes offline local installation after a failed explicit check,
cache eviction/current-code eligibility, oversized manifest/APK responses with
known/missing/underreported lengths, exact-limit acceptance and cumulative overflow
after an initial successful write. All 38 mobile tests, Android build and solution
build pass. Existing repository build warnings remain. The expanded release runbook
documents the runtime flow, one-time fleet bootstrap, fixed channel URL, DNS/TLS,
signing, IIS layout/ACL/authentication/cache settings and device pilot obligations.
