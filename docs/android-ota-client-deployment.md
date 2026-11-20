# Client IIS deployment — internal pilot to client release

**Scope:** Deploy the implemented Android OTA feature onto a client's own IIS and
distribute an APK that checks that client site. This is a deployment procedure;
the client's actual hostname/IP, certificate and directories must be supplied
before applying client-specific configuration.

## 1. Understand which environment is changing

**`192.168.2.33:8806` belongs to our internal remote IIS test environment. It is
not the client's server.** The associated `WMS-OTA-PILOT` certificate is also our
internal pilot certificate, not a certificate to install on every client server.

Keep the internal test site available for internal testing. Create a separate
client deployment with its own endpoint, storage, permissions and TLS setup.
Do not transfer our internal TLS private key to the client.

Related references:

- [Feature and internal pilot guide](android-ota-guide.md)
- [General release runbook](android-ota-release.md)
- [IIS static-file template](../deploy/android-updates/web.config)

## 2. What changes, and where?

| Item | Client deployment action | Location / type of change |
|---|---|---|
| IIS server, site and directory | Create dedicated client release storage/site | Client infrastructure |
| DNS/IP and listening port | Select stable endpoint reachable by client devices | Client network / IIS |
| HTTPS certificate and binding | Use a certificate identifying the client hostname/IP | Client certificate store / IIS |
| Manifest discovery URL | Build APK with the client URL | MSBuild `OtaManifestUrl`; no C# URL edit needed |
| APK URL in manifest | Generate with client-site URL | Manifest-generation command |
| Android TLS trust | Remove internal pilot exception; configure client trust only if needed | Source/resource configuration, detailed below |
| ApplicationVersion | Increase above installed fleet codes | `Mobile.MAUI/Mobile.MAUI.csproj` |
| ApplicationDisplayVersion | Set release label | Same csproj |
| APK signing identity / package | Preserve compatibility with the client's installed app | Existing secure signing setup; do not change identity |
| Operational API endpoint | Keep the client's operational configuration | Independent of OTA; not changed by OtaManifestUrl |
| Updater logic / login UI | Reuse implemented behavior | No client-specific rewrite required |
| Operational API deployment / database | Not required for static APK publication | No new API routes or database work |

**Changing `-p:OtaManifestUrl=...` does not select a different certificate or edit
`network_security_config.xml`.** The current source bundles internal pilot trust
in both Debug and Release builds; there is no automatic per-client trust selector.
Prepare and verify the correct resource configuration for each build environment.

## 3. Step 1 — collect the client's deployment values

Agree these with the client's IIS/network administrator:

1. Client-owned IIS server and persistent physical release directory, outside API
   publish output. Example physical root: `D:\WMS-Releases\Client`.
2. Stable hostname or reserved/static private IP and a port reachable from warehouse
   Wi-Fi/VPN. The clients must not depend on access to our internal company network.
3. TLS approach: system-trusted certificate, internal CA, or controlled pilot
   self-signed certificate. Decide how Android app trust will be established.
4. Manifest path, APK folder, publisher write account and serving read identity.
5. Maximum installed version code, current package identity and compatible APK
   signing key/alias. The client TLS key and APK signing key are different assets.
6. Device installation policy, representative pilot devices and bootstrap method
   (manual or managed APK installation).

This guide uses **illustrative placeholders**, not a newly configured real server:

```text
Site: WMS_APK_UPDATES
Physical root: D:\WMS-Releases\Client
Manifest: https://updates.client.example.com/Production/latest.json
APK: https://updates.client.example.com/Production/apk/wms-1.3.10-build5.apk
```

Replace `updates.client.example.com` with the actual client-controlled hostname.
For an IP-only installation, replace it with the client IP/port, for example
`https://10.20.30.40:8806`, **only if those are the client's agreed values**.

Choose one URL mapping and use it consistently. APKs and manifest redirects must
stay HTTPS and on the same authority (hostname/IP plus port) as the manifest URL.

## 4. Step 2 — create the client's IIS folders and site

On the **client server**, create:

```text
D:\WMS-Releases\Client\
  Production\
    web.config
    latest.json
    apk\
      wms-1.3.10-build5.apk
```

The JSON/APK files are added after building; the directory can initially be empty
apart from `web.config`. Keep a separate non-served backup/archive if desired.

In IIS Manager:

1. Ensure **Static Content** support is installed.
2. Add the site `WMS_APK_UPDATES` with physical path `D:\WMS-Releases\Client`.
3. Choose its application pool; no ASP.NET application runtime is required for
   serving these static files. A dedicated pool using No Managed Code is suitable.
4. Configure HTTPS at the agreed IP/port. If hostname-based/SNI hosting is used,
   configure the agreed hostname and matching certificate. Avoid changing shared
   bindings used by other client services.
5. Copy `deploy/android-updates/web.config` into **`Production\`**, beside the future
   manifest, so its relative `apk` caching rule applies to `/Production/apk/`.
6. Enable Anonymous Authentication for these artifacts and grant the configured
   anonymous serving identity NTFS Read/Read & Execute. Keep write permission for
   the deployment account, not anonymous users.
7. Disable Directory Browsing and WebDAV/client writes. Retain GET/HEAD only.
8. At site-level **SSL Settings**, enable Require SSL and set client certificates
   to Ignore. Configure through server/site administration if the section is locked.
   The current template intentionally does not set folder-level `<access sslFlags="Ssl" />`.
9. Allow the selected port through the client firewall and network/VPN rules.
10. Verify effective MIME/cache settings:
    - `.json`: `application/json`, no-cache/revalidation.
    - `.apk`: `application/vnd.android.package-archive`, versioned immutable caching.

If the physical root is instead `D:\WMS-Releases\Client\Production`, omit
`/Production` from public URLs. Do not include a directory segment in the URL unless
it exists beneath the IIS physical root or is deliberately mapped as a virtual path.

If 500.19 appears, inspect the detailed Config Error/Source locally. The internal
pilot encountered `0x80070021` on a locked SSL section; resolve that setting at the
site level rather than globally unlocking every site or removing HTTPS enforcement.

## 5. Step 3 — provision and verify the client's TLS certificate

### Option A: client hostname with a system-trusted certificate

1. Obtain a certificate from a CA trusted by the target Android devices, with a
   DNS SAN matching the exact client hostname.
2. Install the certificate/private key and intermediate chain on the client IIS
   server and bind it to the release site.
3. Configure client DNS so devices resolve the hostname to the intended listener.
4. Validate the chain, hostname and validity from actual devices.

A client-controlled hostname may resolve privately. Public exposure of IIS is not
inherently required; select a supported certificate-validation method, such as DNS
validation, with the client's certificate administrator.

No custom certificate resource is needed when Android system trust is sufficient.
However, remove the internal pilot trust described in Step 4 before client release.

### Option B: client private IP/internal hostname with private trust

1. Request a dedicated server certificate from the client's managed CA where
   available. For IP access, it must include that exact **IP Address SAN**; for a
   hostname, include its DNS SAN. CN alone is insufficient.
2. Bind it to the client's OTA site and configure the server's required chain.
3. Obtain only the public CA chain/certificate needed for application trust.
4. Add narrowly scoped Android trust for the actual client host as described next.

If no managed CA is available, a dedicated self-signed certificate with the correct
SAN can support a controlled pilot. It creates a certificate-rotation obligation;
do not treat it as an automatically renewable fleet configuration.

The internal guide records the `New-SelfSignedCertificate` command. If adapting it
for a new client pilot, replace the friendly name/subject, SAN and export path,
run it on the client's server, and record the **new** thumbprint. Do not reuse the
internal `AEE35F2D...` thumbprint or copy our internal private key.

## 6. Step 4 — prepare the client Android trust configuration

Inspect these existing source files:

```text
Mobile.MAUI/Platforms/Android/AndroidManifest.xml
Mobile.MAUI/Platforms/Android/Resources/xml/network_security_config.xml
Mobile.MAUI/Platforms/Android/Resources/raw/wms_ota_pilot.pem
```

The manifest already points to the network security configuration; normally that
reference stays the same. The actual content/resources change by trust approach.

### For a system-trusted client certificate

Remove the `192.168.2.33` domain-config that references `@raw/wms_ota_pilot` from
the client configuration, and exclude/remove the internal pilot certificate from
the client artifact. Keep system trust. A compatibility-preserving example is:

```xml
<?xml version="1.0" encoding="utf-8"?>
<network-security-config>
    <base-config cleartextTrafficPermitted="true">
        <trust-anchors>
            <certificates src="system" />
        </trust-anchors>
    </base-config>
</network-security-config>
```

`cleartextTrafficPermitted="true"` preserves the application's existing HTTP API
support. If the client requires HTTPS for all operational traffic too, verify every
operational/printer endpoint before tightening it. OTA independently rejects HTTP
regardless of this compatibility setting.

### For a private-CA or self-signed client endpoint

1. Add the client's public CA certificate, or specific self-signed pilot certificate,
   as an AndroidResource under `Platforms/Android/Resources/raw/`, for example
   `wms_client_ca.pem`. Do not include a private key or `.pfx`.
2. Replace internal pilot trust with the client-specific host/resource:

   ```xml
   <?xml version="1.0" encoding="utf-8"?>
   <network-security-config>
       <base-config cleartextTrafficPermitted="true">
           <trust-anchors>
               <certificates src="system" />
           </trust-anchors>
       </base-config>
       <domain-config cleartextTrafficPermitted="true">
           <domain includeSubdomains="false">updates.client.example.com</domain>
           <trust-anchors>
               <certificates src="system" />
               <certificates src="@raw/wms_client_ca" />
           </trust-anchors>
       </domain-config>
   </network-security-config>
   ```

3. Substitute the actual host only: no scheme, port or path inside `<domain>`.
   For an IP endpoint, use that actual client IP. Trust is host-wide across ports.
4. Verify the resource certificate fingerprint using `certutil -dump`, and compare
   it with the certificate material received from the client administrator. When
   trusting a CA, the resource fingerprint identifies the **CA**, not the leaf
   server certificate: verify the served leaf's chain leads to that CA. When
   directly trusting a self-signed certificate, resource and served thumbprints
   should match.
5. Retain hostname/IP verification; never add an accept-all certificate callback.

These are **configuration examples, not changes already applied to the current
working tree**. Preserve the internal test setup separately when preparing client
artifacts and inspect the final package for the intended trust resources. Do not
assume a Release build automatically excludes internal pilot trust; it currently
does not. Do not ship both environments' trust merely to avoid choosing one.

## 7. Step 5 — build a client-specific baseline

Before building, confirm:

- Client `OtaManifestUrl` and Android trust match the client's environment.
- ApplicationVersion exceeds the installed client fleet's maximum code; do not
  reset to 1 when moving environments or assume internal pilot codes are adequate.
- APK signing key/package remain compatible with the client's installed build.
- Operational API settings remain appropriate for the client; OTA config does not
  migrate or override them.

Commands run from `C:\DBTI\Projects\WMS_TALAVERA` on the build workstation:

```powershell
$ClientManifestUrl = 'https://updates.client.example.com/Production/latest.json'

dotnet publish Mobile.MAUI/Mobile.MAUI.csproj `
  -f net9.0-android `
  -c Release `
  -p:AndroidPackageFormats=apk `
  "-p:OtaManifestUrl=$ClientManifestUrl"
```

Replace the placeholder URL and apply the existing secure release-signing
configuration as well; the command does not itself specify the production keystore.
Use distinct staging folders/output names so an older internal pilot APK cannot
be mistaken for a newly built client artifact.

### How devices receive the first client-configured build

The fixed URL in an already-installed internal pilot build does not change when
you create the client site or change its operational API settings.

- **Usual approach:** manually or through device management install a higher-code,
  same-key client baseline over the existing client APK. No uninstall is normally
  needed. This also installs any required client trust configuration.
- **Optional transition through old OTA:** only if devices can reach their old
  update site and trust it, publish a higher-code transition APK on that old site.
  Its old-site manifest points to an old-site APK URL, while the APK itself embeds
  the new client manifest URL and new trust configuration. The old installed app
  downloads it using old trust; after installation, future checks use the new site.
  Test the transition carefully and retain old hosting during migration.

Our internal remote IIS may not be reachable from the client's network, so do not
assume the transition option is available. Creating a new manifest on the client
site alone does not redirect devices still checking the internal URL.

## 8. Step 6 — generate the client manifest and publish

Copy the exact signed client APK to an existing workstation staging directory.
Example target `1.3.10 / build 5` below is illustrative: select a code above the
client baseline and all relevant installed versions.

```powershell
.\scripts\New-AndroidReleaseManifest.ps1 `
  -ApkPath 'C:\releases\client-ota\wms-1.3.10-build5.apk' `
  -ApkUrl 'https://updates.client.example.com/Production/apk/wms-1.3.10-build5.apk' `
  -ReleaseNotes 'Client WMS release: describe the operator-visible changes.' `
  -OutputPath 'C:\releases\client-ota\latest.json' `
  -AaptPath 'C:\Program Files (x86)\Android\android-sdk\build-tools\35.0.0\aapt.exe'
```

The output directory must already exist; use actual artifact/SDK/client URL values.
The script extracts APK metadata and hashes its bytes. It does not publish, sign,
increment versions or change the embedded manifest URL.

1. Upload the uniquely named APK to the client's `Production\apk\` first.
2. Compare the server copy's SHA-256 with the generated manifest.
3. Stage and atomically replace `Production\latest.json` last on the same volume.
4. Preserve prior manifest copies and immutable APKs.

For a baseline connectivity check, publishing a manifest that advertises the same
code as the installed baseline should yield up to date. For the installation test,
publish a second client-configured APK with a higher code. Do not manually install
that target when testing OTA.

## 9. Step 7 — validate from the client's actual network/devices

1. Verify the client hostname/IP, port and file URLs from warehouse Wi-Fi/VPN.
2. Verify the certificate actually served, SAN, chain and intended app trust. A
   browser exception or workstation-only success is insufficient.
3. Confirm manifest/APK HTTP 200, correct MIME, manifest revalidation and immutable
   versioned APK caching. HEAD alone does not validate a full transfer.
4. Install the client baseline and verify its login-page version/build.
5. Tap Check for updates: successful up-to-date/newer-release result; no Connection
   failure. Confirm the request appears in the **client site's IIS logs**, not the
   internal test site's logs, to catch a wrong embedded URL.
6. Publish a higher-code target and verify Check → Download → Install → Android
   confirmation → higher installed code. Confirm permission settings require an
   explicit Install action on return.
7. Verify login/API access, scanner, endpoint settings and safe warehouse workflows.
8. Exercise Later, Cancel, Wi-Fi loss and retry; document screen-off/app-switch
   behavior without promising background guarantees.
9. Record device model/OS, package, codes, endpoint, certificate/CA identity,
   timestamp, outcome and who approved deployment before fleet announcement.

Keep the manifest URL stable and use full trust-validated tests, not curl `-k` or
accept-all TLS code. If Sophos terminates TLS, the device-visible certificate and
hostname are those of the proxy listener; configure the manifest URL and app trust
for that actual endpoint and protect the proxy-to-IIS connection appropriately.

## 10. Later releases and handover

For each ordinary release on an unchanged client endpoint/trust configuration:

1. Increase display version/build code; keep signing identity and package.
2. Build with the same **client** OtaManifestUrl and intended trust resources.
3. Generate client-site manifest from the exact signed APK.
4. Upload immutable APK first, manifest last; pilot then announce.

No client-specific C# updater rewrite or API deployment is needed for this normal
release cycle. New server URL, trust anchor, signing identity or hostname/IP is a
migration, not just an APK filename change. Plan certificate renewal and trust
overlap before replacing a directly trusted self-signed certificate.

Handover record:

```text
Client / environment:
IIS server, site, physical root:
Manifest URL and APK URL prefix:
Network / DNS / firewall owner:
TLS certificate subject, SAN, issuer, expiry and thumbprint:
App trust anchor fingerprint (if private CA/self-signed):
APK package and signing-key owner (no passwords):
Current published display version / version code:
Baseline distribution method and fleet maximum installed code:
Release publishing account and backup location:
Pilot device / date / result:
Certificate renewal and support owner:
```

**Documentation-only clarification:** the current internal pilot configuration
remains intact. A real client configuration cannot be finalized until its endpoint,
certificate/trust approach and signing/fleet details are supplied.
