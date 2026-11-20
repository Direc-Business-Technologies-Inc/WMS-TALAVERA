# Design — Android Over-The-Air APK Update

**Date:** 2026-10-19 (revised 2026-11-19)
**Status:** Confirmed — user-requested revision
**Mode:** FEATURE
**Scope:** Android `Mobile.MAUI` + static HTTPS IIS release hosting
**Related:** [requirements.md](requirements.md), [tasks.md](tasks.md)

## Decision correction and rationale

**2026-11-20 placement revision:** The user requested access before authentication
during the device pilot. `Components/Pages/Login/Login.razor` now hosts the reused
`AppUpdateAction` below the credential form and installed version/build label;
`ModulesNavigation.razor` no longer hosts it. Keep update controls outside the
login form so update actions cannot submit credentials. Use a scrollable/minimum-
height login layout. Local pending-install reporting follows the login component's
initialization/return, with no automatic OTA requests. Earlier homepage-only and
pre-login-deferred statements are superseded by this placement decision.

The 2026-11-19 operator-managed workflow supersedes the October startup enforcement design. Replace the proposed `UpdateGate` with a homepage **Check for updates** action. Retire startup discovery, Router gating, mandatory states, automatic resume manifest fetching, and pilot-to-mandatory promotion. Preserve IIS delivery, numeric comparison, verified downloads, and Android installation.

Operators choose an appropriate time after a release announcement. This avoids launch dependencies and warehouse interruptions. The accepted trade-off is that release adoption depends on communication; old versions remain usable. A legacy `Mandatory` field is ignored, including `true` (Req 1.2, 2.2).

## Repository context

The previous plan located the following plumbing; implementation must reverify current symbols/line numbers before editing:

| Existing plumbing | Location |
|---|---|
| Mobile DI | `Mobile.MAUI/Services/Extensions.cs` |
| Router and host | `Mobile.MAUI/Components/Routes.razor`, `MainPage.xaml` |
| Endpoint storage/defaults | `ViewModel/ClientEndpointVM.cs`, `Helpers/EndpointHelper.cs`, `Helpers/EndpointDefaults.cs` under `Mobile.MAUI` |
| Operational HTTP/auth | `Mobile.MAUI/Services/ApiClientService.cs`, `JWTAuthStateProvider.cs` |
| Android entry/platform code | `Mobile.MAUI/Platforms/Android/MainActivity.cs`, `AndroidManifest.xml` |
| Build identity/version | `Mobile.MAUI/Mobile.MAUI.csproj` |

Review of this checkout did not locate the proposed `AppUpdateService`; this remains an implementation plan. Locate the actual routed homepage and its closest UI/dialog conventions before wiring the action. The earlier plan's statement that no mobile test project exists is not a current verified fact; inspect available tests before choosing coverage.

Target stack from the existing plan: .NET 9 MAUI Blazor Hybrid, Radzen, Android minimum API 24; reverify build prerequisites at implementation time. No database, domain, integration, or operational API changes are needed.

## Flow

```mermaid
sequenceDiagram
    participant O as Operator
    participant H as Homepage / update dialog
    participant S as AppUpdateService
    participant I as HTTPS IIS
    participant A as Android installer
    Note over H,S: Launch and normal resume do not fetch updates
    O->>H: Check for updates
    H->>S: CheckAsync (single-flight)
    S->>I: GET latest.json (revalidate)
    S-->>H: UpToDate / Available / CheckFailed
    H-->>O: Explicit result, versions and available actions
    O->>H: Download update (or Later)
    H->>S: Download selected release
    S->>I: GET versioned APK
    S->>S: Verify SHA-256
    S->>A: Verified content URI; operator confirms install
    Note over H,S: Return/next launch: pending target only
    S->>S: Read installed version locally
    S-->>H: Installed / Not completed; no network request
```

## Components and contracts

### IIS and manifest (Req 1, 5, 6, 9)

Keep fixed build/deployment-configured HTTPS `latest.json`, separate staging/production locations and persistent release storage independent of API publish output. Require trusted TLS, read ACLs, no directory browsing, APK MIME `application/vnd.android.package-archive`, manifest no-cache/revalidation, and immutable versioned APKs.

```json
{
  "Version": "1.0.5",
  "VersionCode": 5,
  "ApkUrl": "https://updates.client.example.com/android/apk/1.0.5.apk",
  "Sha256": "<64 hex chars computed from the APK>",
  "ReleaseNotes": "Bug fixes."
}
```

Validate JSON, positive integer code, non-empty display version, 64-hex hash, and intended-site absolute HTTPS APK URL. Ignore unknown legacy `Mandatory`; do not publish it in new manifests. APK metadata/hash must match the exact release artifact. SHA-256 detects corruption; trust derives from signing identity.

### Update service (Req 1–3, 7, 9)

Proposed file: `Mobile.MAUI/Services/AppUpdateService.cs`, registered through existing DI. Own an HTTP client independent of `ApiClientService` and endpoint settings. Construction/registration performs no requests. Require bounded timeout, cache revalidation, trusted certificates, and no HTTPS-to-HTTP redirects.

`CheckAsync` runs only on explicit Check/Retry and returns `UpToDate`, `Available`, or `CheckFailed`. Compare the Android installed integer code safely; verify MAUI `AppInfo.Current.BuildString` against a real built APK. Do not compare display strings. Failures never escape into startup or masquerade as UpToDate.

Use a service-level single-operation guard as well as disabled UI actions. Download a snapshot of the selected manifest to private cache with progress/cancellation; verify its hash before installer hand-off. Remove partial/mismatched files and release the busy state on every exit path. Do not mutate operational transaction state. Record check outcome/time in `Preferences`.

### Homepage action and optional dialog (Req 2, 7, 8)

Locate and reuse the actual homepage/component conventions before choosing exact component files. Add Android-only **Check for updates**, an action button, not a persistent toggle. Display installed version in the update UI.

States: `Idle`, `Checking`, `UpToDate`, `Available`, `Downloading`, `ReadyToInstall`, `CheckFailed`, `DownloadFailed`, `InstallPending`, `Installed`, `NotCompleted`.

- Checking: busy indicator; prevent repeated checks/downloads.
- UpToDate: explicit message and installed version.
- Available: installed/latest versions, release notes, **Download update**, **Later**.
- Downloading: progress and Cancel; cancellation discards partial content.
- Errors: readable reason, explicit retry, and dismissal; work remains available.
- Later/dismissal never persists an enforcement state. No Router wrapper, redirect, route hiding, timer, reconnection hook, navigation check, or automatic update badge request.

A dialog may temporarily own focus for the selected action but is dismissible; it must not become a workflow gate.

### Android installer and local completion (Req 4)

Proposed platform implementation: `Mobile.MAUI/Platforms/Android/ApkInstaller.cs`. Add `REQUEST_INSTALL_PACKAGES`, non-exported FileProvider with read grants, and narrowly scoped cache paths in `Resources/xml/file_paths.xml`. Verify runtime package authority: the prior plan noted `AndroidManifest.xml` package versus csproj `ApplicationId` discrepancy; do not guess or change identity as part of OTA.

Guard per-app installation permission APIs to Android API 26+; verify API 24–25 behavior. Explain missing permission and open settings. On return, require an explicit Install action; revalidate cached APK before hand-off. Use `Intent.ActionView`, APK MIME, `content://`, and read permission grants; Android asks the operator to confirm.

Persist only non-secret pending target code/display version before installer hand-off so process death/relaunch is supported. Installer launch is not installation success. On installer return or next launch, if a target is pending, read installed version locally: code >= target means completion; otherwise installation is not completed. Clear the pending marker after reporting the result; an explicit retry must revalidate any retained APK. Do not fetch the manifest, automatically reinstall, or block access. Settings-return handling is scoped to an explicit permission request, not all resumes.

## Correctness properties

| Property | Observable invariant | Requirements |
|---|---|---|
| CP1 | Launch/normal resume/navigation/reconnection/endpoint edits issue zero OTA network requests. | 2.5, P6, P7 |
| CP2 | Only explicit checks fetch the manifest; failure is distinct from up to date. | 1.5, 1.6 |
| CP3 | Only a numerically newer code offers download; legacy Mandatory never gates work. | 1.2, 2.1–2.4 |
| CP4 | At most one update operation runs; failure/cancellation releases busy state. | 2.6, 3.6 |
| CP5 | Mismatched/partial APKs cannot reach installation; untrusted/non-HTTPS transport is rejected. | 3.2–3.6, 6.2 |
| CP6 | Success requires installed code >= pending target, never merely installer launch; completion checks are local. | 4.4 |
| CP7 | Operational endpoint edits do not alter the fixed update URL; APIs/auth/scanning/routing are preserved. | 9.1, P1–P9 |

## Validation and errors

Use suitable existing test infrastructure if it can cover pure version/manifest/single-flight logic without requiring MAUI runtime; do not assume or add a new project. Property-based testing: **NOT APPLICABLE** for the MVP; a boundary matrix and device/network checks directly exercise these finite states.

Required checks:

1. Inspect network activity: cold launch, normal resume, navigation, reconnect and endpoint edits produce no manifest/APK requests.
2. Manual checks: equal/lower/newer codes, legacy Mandatory true/false, malformed JSON, timeout, offline, TLS failure. Show explicit results and keep work available.
3. Rapid taps produce one operation; retries work after failures. Later/dismissal works.
4. Download progress/cancel, interrupted download, missing APK, hash mismatch, HTTP URL and downgrade redirect: no unverified installer hand-off or partial files.
5. Permission settings return requires confirmation; supported Android versions work correctly.
6. Installer cancellation shows not completed; completed same-key upgrade confirms locally. Repeat with app process restart and pending target.
7. Verify IIS headers/MIME/TLS, exact artifact hash/version, immutable APK upload before manifest, and release storage isolation.
8. Regression-check login, token refresh, scanner, endpoint settings, transactions and quantity validation.

## Publishing, recovery and consequences

Build a signed higher-code APK, generate manifest metadata/hash from that artifact, upload APK then manifest, pilot using explicit checks, then announce the release. Include “Open the mobile homepage → Check for updates → Download update → confirm Android installation.” There is no promotion to mandatory.

Retain release artifacts/manifest copies. Reverting the manifest changes future discovery, not installed APKs; repair installed bad builds with a higher-code same-key APK. Adoption is operator-managed. Homepage-only discovery requires access to the homepage; pre-login action and adoption tracking remain deferred.
