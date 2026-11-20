# Requirements — Android Over-The-Air APK Update

**Date:** 2026-10-19 (revised 2026-11-19)
**Status:** Confirmed — user-requested revision
**Mode:** FEATURE
**Scope:** `Mobile.MAUI` (Android only) + static release hosting on client IIS
**Related:** [design.md](design.md), [tasks.md](tasks.md)

## Decision correction — 2026-11-19

**2026-11-20 placement revision:** At the user's request during the device pilot,
move the optional update action from the authenticated homepage to the login page,
and display the installed mobile display version/build there. No sign-in is
required for manual updates. This supersedes the homepage-only/pre-login-excluded
placement statements below; all optional/manual-only, transport, integrity and
installer constraints remain active. No discovery is triggered by opening login.

At the user's request, operator-initiated, optional updates replace the previously confirmed startup-check and mandatory-gate design. There is no startup discovery, automatic resume discovery, or mandatory enforcement. This supersedes the October startup/blocking decisions; fixed HTTPS IIS hosting and the download/verification/Android installation process remain in scope.

## Introduction and user stories

Operators receive release announcements from their team and choose when to check and install updates. The app stays usable throughout discovery failures and deferred updates.

- As an operator, I can tap **Check for updates** on the homepage and see whether a newer build is available.
- As an operator, I can review release notes, download an update, or choose **Later** without losing access to warehouse work.
- As a release operator, I can publish a signed APK and artifact-derived manifest independently of API deployment, pilot it, and communicate the release to operators.

## Glossary

- **Manifest:** IIS-hosted `latest.json` describing the available Android APK.
- **VersionCode:** monotonically increasing Android integer build identifier; authoritative for comparison.
- **Display version:** human-readable version shown to operators.
- **Guided install:** verified APK download followed by Android's explicit installation confirmation.
- **Pending installation:** a verified target handed to settings/installer whose installed version has not yet been confirmed locally.
- **Check:** an explicit operator action, including Retry, that fetches the manifest.

## Requirements

### 1. Version discovery

- **1.1** IIS SHALL expose a fixed HTTPS manifest URL reachable by target devices.
- **1.2** The manifest SHALL contain `Version`, `VersionCode`, `ApkUrl`, `Sha256`, and `ReleaseNotes`. `Mandatory` is removed from the active contract. If a legacy manifest contains it, the app SHALL ignore it and SHALL NOT enforce an update.
- **1.3** IIS SHALL require manifest revalidation/prevent stale use; versioned APKs MAY use immutable caching.
- **1.4** Manifest/APK publication SHALL require no API rebuild or deployment.
- **1.5** WHEN the operator taps the Android homepage **Check for updates** button or explicit Retry, THEN the app SHALL check the fixed build/deployment-configured URL, independent of operational endpoint settings.
- **1.6** WHEN checking fails or times out, THEN the app SHALL report **Unable to check for updates**, offer Retry/dismissal, and keep WMS functionality available. Failure SHALL NOT be reported as up to date.

### 2. Comparison and operator control

- **2.1** The app SHALL compare installed and advertised `VersionCode` numerically.
- **2.2** Updates SHALL be optional. No update state SHALL gate the Router, login, or WMS functionality, including when a legacy manifest contains `Mandatory: true`.
- **2.3** WHEN the advertised code is newer, THEN the app SHALL show installed/latest versions, release notes, **Download update**, and **Later**. Download SHALL start only after explicit confirmation.
- **2.4** WHEN the advertised code is equal to or lower than installed, THEN the app SHALL explicitly show **You're up to date** and the installed version; it SHALL NOT offer a downgrade.
- **2.5** App launch, normal resume, navigation, reconnection, and endpoint edits SHALL NOT trigger update discovery. No timer, background polling, or automatic badge check is included.
- **2.6** WHEN a check/download is active, THEN repeated actions SHALL NOT start concurrent update operations; the UI SHALL show checking/busy state and disable conflicting actions. Later/dismissal SHALL leave the app usable.
- **2.7** The publisher MAY restore a previous manifest without API deployment. This changes what subsequent manual checks advertise; it SHALL NOT downgrade installed APKs. A defective installed build requires a higher-code APK with the same signing identity.

### 3. Download and integrity

- **3.1** The APK SHALL download to app-private cache.
- **3.2** Its computed SHA-256 SHALL match the selected manifest's hash before installation is offered.
- **3.3** WHEN the hash mismatches, THEN the file SHALL be deleted, an error shown, and installation refused.
- **3.4** Download SHALL show progress and allow cancellation.
- **3.5** Manifest/APK requests SHALL require trusted HTTPS and reject HTTPS-to-HTTP redirects. Target-device reachability SHALL be verified during the pilot.
- **3.6** Failed/cancelled downloads SHALL discard partial files and preserve application state and usability.

### 4. Android installation

- **4.1** Only a verified APK SHALL be handed to Android's installer through a FileProvider `content://` URI.
- **4.2** Installation permission SHALL be checked using OS-version-appropriate behavior.
- **4.3** WHEN installation permission is disabled, THEN the UI SHALL explain and open the appropriate system settings; return SHALL NOT automatically start installation without operator confirmation.
- **4.4** After installer hand-off, the app SHALL locally compare installed code with the pending target on return or next launch. It SHALL NOT fetch the manifest automatically. Success SHALL be shown only when installed code is at least the target; otherwise show installation not completed and permit dismissal or explicit retry. Do not depend on a reliable installer decline result.
- **4.5** No silent or privileged installation SHALL be attempted.

### 5. Publishing

- **5.1** Manifest display version and version code SHALL be extracted from the built APK.
- **5.2** Manifest SHA-256 SHALL be computed from that exact APK.
- **5.3** The publisher SHALL manually increase `ApplicationVersion` for each release; no auto-increment feature is included.
- **5.4** Upgrades SHALL retain the release signing identity.
- **5.5** A staging IIS manifest/location SHALL support pilot devices.
- **5.6** A pilot SHALL verify installation, version code, hash, and device reachability before fleet announcement.
- **5.7** The runbook SHALL cover build, one artifact-to-manifest command, upload immutable APK first and manifest last, pilot, and operator announcement with homepage instructions. There SHALL be no mandatory-flag promotion or API deployment step.

### 6. Security

- **6.1** IIS SHALL expose only intended read-only release artifacts, with no directory browsing or new anonymous API endpoint.
- **6.2** Manifest and APK SHALL use trusted HTTPS.
- **6.3** SHA-256 is corruption detection; Android APK signature verification remains the installation trust boundary.
- **6.4** Existing authentication/authorization SHALL remain unchanged.

### 7. Diagnostics and UI

- **7.1** Each explicit check's outcome/time SHALL be recorded locally using non-secret preferences.
- **7.2** Failures SHALL have readable reasons and explicit retry/dismissal paths.
- **7.3** Update UI SHALL display installed/target versions and support guidance. **Check for updates** SHALL be an action button, not a toggle or scanner action.

### 8. Platform scope

- **8.1** Installation is Android only.
- **8.2** Other targets SHALL omit the Android update action and perform no update work.

### 9. Hosting and recovery

- **9.1** Fixed manifest configuration SHALL be independent of `endpoint-settings`, Polaris defaults, and operational API configuration.
- **9.2** `ApkUrl` SHALL be an absolute HTTPS URL to a versioned APK on the intended IIS update site.
- **9.3** Runbook recovery SHALL distinguish changing the advertised release from repairing an already-installed APK with a higher-code same-key build.

## Scope and preservation

In scope: Android homepage action, optional update UI, dedicated update service, integrity verification, Android installer hand-off, static IIS hosting, manifest generation, and release instructions.

Out of scope: startup checks, mandatory enforcement, background discovery, pre-login update action, silent installation, MDM, delta updates, non-Android updates, in-app downgrade, publishing admin UI, and fleet-adoption tracking. Homepage-only access means an old build unable to log in may need manual APK distribution; pre-login access can be separately planned if needed.

- **P1** Preserve login, authentication, and token refresh.
- **P2** Preserve `endpoint-settings` and `ClientEndpointVM` compatibility.
- **P3** Preserve `ApiClientService`, including 401 behavior; the updater uses its own HTTP client.
- **P4** Preserve scanner broadcasts and scanning workflows.
- **P5** Preserve existing API routes/authentication.
- **P6** Startup SHALL have no OTA network dependency or update-check timeout delay.
- **P7** Preserve routing/layout initialization; do not add a root update gate.
- **P8** Preserve scan-first transaction selection, fresh quantity validation, and other operational workflows.
- **P9** Mobile-only release publication SHALL require no API deployment.
