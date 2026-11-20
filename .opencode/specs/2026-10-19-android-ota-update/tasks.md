# Tasks — Android Over-The-Air APK Update

**Date:** 2026-10-19 (revised 2026-11-19)
**Status:** Confirmed — user-requested revision
**Mode:** FEATURE
**Scope:** Android `Mobile.MAUI` + static HTTPS IIS release hosting
**Related:** [requirements.md](requirements.md)
**Spec:** [design.md](design.md)
**Goal:** Operator-initiated optional updates through a homepage action, preserving verified download/installation and independent IIS publication.

**Implementation review (2026-11-20):** Repository changes and automated validation are recorded in [implementation.md](implementation.md). Live IIS configuration and device/preservation pilot checkpoints remain pending; they are not implied complete by a successful desktop build.

## Decision correction and constraints

**2026-11-20 placement revision:** Per the device-pilot request, move OTA access
to `Components/Pages/Login/Login.razor`, outside the credential form, and show
the installed version/build. Remove the authenticated-homepage placement. This
supersedes homepage-only and pre-login-deferred statements in the original tasks.

This revision supersedes the October startup check, root `UpdateGate`, mandatory enforcement, and automatic resume discovery tasks. Do not implement them. The user approved optional, manual updates on 2026-11-19.

- Reverify current MAUI framework/minimum SDK, package identity, homepage location, UI conventions, and test infrastructure before implementation. The original plan targeted .NET 9 Android/API 24; these are not a substitute for inspecting current project files.
- Preserve routing/authentication, `ApiClientService`, endpoint settings, scanners and transaction workflows.
- No OTA request during launch, ordinary resume, navigation, reconnect, or endpoint edits. Service initialization is inert.
- No API project/deployment, database, integration, signing-identity change, or new test project is required.
- Implementation files below are proposed unless explicitly described as existing; no tasks are marked implemented by this planning revision.

## Phase 1 — Verify insertion points and hosting

### Task 1.1: Locate current homepage, lifecycle and validation seams
_Requirements: 1.5, 2.5, 4.4, 8.1, 8.2, P1–P8_

- Inspect `Mobile.MAUI/Mobile.MAUI.csproj`, `Components/Routes.razor`, `MainPage.xaml`, `Services/Extensions.cs`, Android lifecycle/platform files, and closest homepage dialog/action conventions.
- Record the actual routed homepage/component files before editing; do not guess their names.
- Identify a local-only pending-install completion hook and current tests capable of covering pure logic; correct the original assumption that no mobile test project exists.
- Verify installed integer version API and runtime package/provider authority; investigate the previously noted manifest/csproj identity discrepancy without changing package identity.
- **Done when:** exact insertion points, build prerequisites, platform guards and applicable validation commands are documented for implementation.

### Task 1.2: Confirm IIS contract and configuration
_Requirements: 1.1–1.4, 1.2, 3.5, 5.5, 6.1–6.4, 9.1, 9.2, P9_

- Confirm staging/production fixed HTTPS manifest URLs and persistent versioned APK storage separate from API output.
- Configure trusted TLS, read ACLs, no directory browsing, APK MIME and manifest no-cache/revalidation.
- Define `Version`, `VersionCode`, `ApkUrl`, `Sha256`, `ReleaseNotes`; omit `Mandatory`. Document that legacy Mandatory is ignored.
- Validate positive integer code, display version, 64-hex hash and intended-site absolute HTTPS APK URL; reject insecure redirects.
- **Checkpoint:** workstation and pilot device can retrieve intended artifacts with correct MIME/cache/TLS behavior, and API deployment cannot remove them.

## Phase 2 — Update service and integrity

### Task 2.1: Implement explicit, single-flight checking
_Requirements: 1.5, 1.6, 2.1–2.6, 7.1, 9.1, P3, P6, P7_

- Add proposed `Mobile.MAUI/Services/AppUpdateService.cs` and register through existing `Services/Extensions.cs` without fetching during construction/registration.
- Own a bounded-timeout HTTP client; request manifest revalidation and enforce trusted HTTPS/no downgrade redirects.
- Return `UpToDate`, `Available`, `CheckFailed`; safely compare installed integer code. Ignore legacy Mandatory, including true.
- Guard concurrent operations at service level; release guard on every exit; record check outcome/time in `Preferences`.
- **Done when:** explicit checks handle equal/lower/newer, invalid manifest, offline and timeout correctly; registration/launch makes zero OTA requests and rapid taps start one operation.

### Task 2.2: Implement verified cancellable downloads
_Requirements: 2.6, 3.1–3.6, 7.2_

- Download the explicitly selected release snapshot to private cache with progress/cancellation and secure redirect handling.
- Verify SHA-256 before installation; delete partial/cancelled/mismatched files. Provide readable errors and explicit retry.
- **Checkpoint:** valid APK passes; interruption, cancellation, missing file, bad hash, HTTP and downgrade redirects never offer installation or leave partial artifacts; subsequent retries work.

## Phase 3 — Homepage UI and Android installation

### Task 3.1: Add optional homepage update action
_Requirements: 1.5, 1.6, 2.2–2.6, 7.2, 7.3, 8.1, 8.2, P1, P4, P7, P8_

- In the homepage files located by Task 1.1, add Android-only **Check for updates** as an action button.
- Follow existing component/dialog conventions; show Checking and disable conflicting actions while busy.
- Show explicit UpToDate with installed version, or installed/latest versions and release notes with **Download update** and **Later**.
- Add progress/Cancel, readable errors, Retry and dismissal. Download only after confirmation.
- Preserve Router/auth cascade/layout behavior; add no root gate, polling, connectivity check, automatic badge fetch or navigation-triggered discovery.
- **Done when:** every outcome can leave warehouse work accessible; legacy Mandatory true is still dismissible; rapid taps cannot duplicate work.

### Task 3.2: Add Android installation and local completion handling
_Requirements: 4.1–4.5, 7.2, 8.1, 8.2, P6_

- Add proposed `Platforms/Android/ApkInstaller.cs`, `REQUEST_INSTALL_PACKAGES`, non-exported FileProvider/read grants and narrowly scoped `Resources/xml/file_paths.xml` under `Mobile.MAUI`.
- Use verified runtime package authority. Guard per-app permission APIs to API 26+ and verify API 24–25 behavior where supported.
- Explain unknown-sources permission and open settings; returning requires an explicit Install action, with cached artifact revalidation.
- Hand only a verified APK to Android using `content://`, APK MIME and explicit system confirmation.
- Persist pending target code/display version before installer hand-off. After installer return or next launch, compare installed code locally; report success only at/above target, otherwise not completed. Clear the handled marker; explicit retry revalidates cached content.
- Never auto-fetch a manifest or auto-install on resume; no enforcement state survives cancellation.
- **Checkpoint:** same-key upgrade works without uninstall; cancellation, settings return, process death and next-launch completion produce truthful results with zero automatic OTA requests.

## Phase 4 — Publishing and validation

### Task 4.1: Provide artifact-derived manifest and operator runbook
_Requirements: 2.7, 5.1–5.7, 6.1–6.3, 9.2, 9.3, P9_

- Document manual `ApplicationVersion` increase and same release signing identity.
- Provide one documented command/script extracting APK display version/code and SHA-256, using release notes and configured HTTPS APK URL. Generate no Mandatory flag.
- Publish immutable APK first, manifest last; pilot via explicit check before announcing fleet availability. Do not promote to mandatory.
- Provide announcement instructions: homepage → **Check for updates** → review → **Download update** → Android confirmation.
- Retain prior artifacts/manifest copies and explain advertised-release rollback versus higher-code same-key repair. Document homepage-only access limitation and operator-managed adoption.
- **Done when:** another release operator can generate matching metadata/hash and follow the runbook without API deployment.

### Task 4.2: Execute pilot, network and preservation checks
_Requirements: 1.1–1.6, 2.1–2.7, 3.1–3.6, 4.1–4.5, 5.5, 5.6, 6.1–6.4, 7.1–7.3, 8.1, 8.2, 9.1–9.3, P1–P9_

- Observe zero OTA traffic during launch, ordinary resume, navigation, reconnect and endpoint edits; include a launch with a pending installer target to prove completion is local.
- Exercise manual equal/lower/newer results, legacy Mandatory true/false, Later, errors/timeouts, rapid taps and retry.
- Exercise verified download, progress/cancel, interrupted transfer, hash mismatch, TLS/redirect rejection, permission settings, installer cancellation, completed install and process restart.
- Verify staging/production configuration, metadata/hash, MIME/cache headers, artifact publication ordering and release storage isolation.
- Regression-check login/token refresh, endpoint settings/401 behavior, scanner broadcasts, transaction selection and fresh quantity validation.
- Run relevant existing pure-logic tests identified in Task 1.1 and the Android build supported by current repository guidance. Original planned build command (reverify target first):

```powershell
dotnet build Mobile.MAUI/Mobile.MAUI.csproj -f net9.0-android
```

- **Done when:** device/network/IIS and regression results are recorded before fleet announcement. Do not describe installation as verified from a desktop build alone.

## Deferred scope

Mandatory enforcement, startup/background discovery, pre-login update access, fleet-adoption tracking, silent install, delta updates and non-Android updates are excluded. No API deployment is required for mobile-only releases.
