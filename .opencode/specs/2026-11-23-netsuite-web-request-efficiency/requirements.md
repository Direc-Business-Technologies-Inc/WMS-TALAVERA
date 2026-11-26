# NetSuite Web Request Efficiency and Busy-Error Reliability

## Phase 1 — Requirements

- **Date:** 2026-11-23
- **Status:** Confirmed
- **Mode:** BUGFIX with measurement-gated optimization
- **Scope:** Web read lifecycle, integration-cache caller consistency, busy-state presentation, and operational validation
- **Specification identifier:** `2026-11-23-netsuite-web-request-efficiency`
- **Related specifications:**
  - [NetSuite interim optimization requirements](../2026-10-07-netsuite-interim-optimization/requirements.md)
  - [Web fetch optimization requirements](../2026-10-08-web-fetch-optimization/requirements.md)
  - [Web grid refresh reliability requirements](../2026-11-06-web-grid-refresh-reliability/requirements.md)
- **Companion documents:** [Design](./design.md), [Tasks](./tasks.md)

## Introduction

Users report increased “NetSuite is busy” notifications. Current source confirms that interactive reads can produce this outcome when they cannot obtain a local request permit before the configured deadline.

The investigation also identified inconsistent cancellation propagation, item-picker failures converted into successful empty results, and notification amplification. These are actionable defects or risks, but their contribution to the production increase has not been measured.

The objective is to **reduce avoidable upstream work, report read outcomes truthfully, and establish evidence for further optimization without weakening transaction safety**.

### Repository context

- The affected web and integration projects target **.NET 8**; existing **xUnit, bUnit, and WireMock** test projects can cover the changes.
- Existing grid coordination, caching, admission limits, and retry mechanisms should be extended—not replaced.
- Previous specifications already cover much of this infrastructure. This is a **residual-defect and operational-validation plan**, not a proposal to build it again.
- The focused integration baseline from the investigation is **29 tests passed**. Production attribution, deployed-build verification, and browser measurements remain outstanding. This is historical investigation evidence, not an implementation verification result.

## Glossary

- **Admission:** Obtaining a local permit before dispatching a NetSuite business request.
- **Admission busy:** An interactive read exceeds its admission deadline; distinct from an upstream HTTP 429.
- **Single-flight:** Multiple equivalent callers share one active upstream read.
- **Waiter:** One caller awaiting a shared read.
- **Superseded read:** A read made obsolete by a newer user selection or request.
- **Scope:** User identity, authorization, subsidiary, and business-query context.
- **Fresh read:** An explicit request that bypasses completed cached data under the existing freshness policy.
- **Stale data:** Previously successful data retained after a failed refresh and clearly identified as not refreshed.

## Current behavior and bug conditions

1. **Local saturation**
   - Interactive reads default to a 10-second admission deadline.
   - Expiry can produce the busy exception without dispatching the business request.
   - Evidence: `Integration.NS/Services/NetSuiteApiClientService.cs:137–154`.

2. **Incorrect empty-success fallback**
   - Failed or cancelled item-picker actions can return an empty result that the shared grid records as successful.
   - Evidence: `Web.BlazorServer/Components/Custom/ItemDataGrid.razor.cs:121–132`.

3. **Disconnected cancellation**
   - The shared grid cancels its active intent token, but the item picker uses an independent token.
   - Evidence: `Web.BlazorServer/Components/Shared/Abstraction/AppDataGrid.razor.cs:229–245` and `Web.BlazorServer/Components/Custom/ItemDataGrid.razor.cs:43–51`.

4. **Inconsistent shared-read cancellation**
   - Compatibility cache factories do not receive the shared-flight token; item decorators capture a caller token instead.
   - Evidence: `Integration.NS/Implementations/Others/Caching/GridResultCache.cs:134–142` and `Integration.NS/Implementations/Others/Caching/CachedItemsIntegration.cs:18–24`.

5. **Unconfirmed performance contributors**
   - Repeated initialization, uncached lookups, and permit-held retry delays are candidates for measurement—not established causes of the reported increase.

## 1. Production attribution and baseline

### 1.1 Deployment inventory

WHEN production validation begins, THEN the investigation SHALL record:

- Deployed web and API build identifiers.
- Effective process counts, including recycle/deployment overlap where applicable.
- Effective admission, concurrency, and HTTP-timeout settings.
- Known consumers sharing the NetSuite account.
- Verified account concurrency entitlement, with unknowns explicitly marked.

### 1.2 Failure classification

WHEN an affected read fails, THEN available diagnostics SHALL distinguish:

- Local admission expiry.
- Caller cancellation.
- Upstream HTTP 429.
- Upstream HTTP/network timeout or transport failure.
- Other upstream failures.

A local admission expiry SHALL NOT be reported operationally as proof of an upstream rejection.

### 1.3 Comparable measurements

WHEN evaluating an optimization, THEN before-and-after measurements SHALL use comparable identity/scope, filters, page size, dataset, concurrency, and environment.

Measurements SHALL include:

- Business requests dispatched per scenario.
- Admission wait and busy outcomes.
- HTTP attempts, duration, and retry/scheduling time.
- Cache hit/miss or bypass outcomes for targeted reads.
- Browser action-to-visible-result timing.

Logs SHALL exclude credentials, tokens, and unnecessary sensitive payloads.

## 2. Truthful read outcomes

### 2.1 Failure propagation

WHEN an item-picker read fails, THEN it SHALL propagate a failure outcome to the shared grid rather than return successful empty data.

### 2.2 Cancellation propagation

WHEN an affected read is cancelled, THEN it SHALL remain cancellation throughout the action and grid layers and SHALL NOT become successful empty data.

### 2.3 Genuine empty success

WHEN a successful read returns zero records, THEN the grid SHALL display a valid empty result and clear an earlier refresh error.

### 2.4 Scope-safe recovery

WHEN refresh fails for the same scope, THEN previously successful rows MAY remain visible with a stale indication.

WHEN the scope changes, THEN rows from the previous scope SHALL NOT be presented as results for the new scope.

## 3. End-to-end cancellation and shared-read ownership

### 3.1 Superseded item searches

WHEN a newer grid request supersedes an item search, THEN cancellation SHALL reach the old caller without waiting for the next getter invocation.

### 3.2 Shared-read independence

WHEN one waiter cancels while another still needs the shared read, THEN the remaining waiter SHALL continue unaffected.

### 3.3 Last-waiter cancellation

WHEN every waiter leaves an unfinished shared read, THEN cancellation SHALL be signalled to the underlying operation.

This requirement SHALL NOT imply that cancellation guarantees termination of work already executing inside NetSuite.

### 3.4 Queued cancellation

WHEN a queued read is cancelled before admission, THEN it SHALL NOT later dispatch its business request when capacity becomes available.

### 3.5 Targeted dropdown migration

WHEN an in-scope remote dropdown load is superseded or disposed, THEN its cancellation SHALL propagate through the feature handler and integration boundary.

Affected providers SHALL be enumerated in Design; this requirement does not authorize an unrelated application-wide rewrite.

## 4. Request reduction and targeted caching

### 4.1 Repeated-load verification

WHEN duplicate initialization or repeated lookup traffic is suspected, THEN actual upstream dispatches SHALL be measured or deterministically reproduced before claiming a request multiplier.

### 4.2 Redundant initialization

WHEN multiple initialization paths dispatch equivalent reads without a distinct business purpose, THEN the affected component SHALL use one initialization owner while preserving saved settings and initial loading.

### 4.3 Cache-candidate assessment

WHEN proposing additional caching, THEN the assessment SHALL document:

- Request frequency and repeated-key opportunity.
- Latency or permit-occupancy contribution.
- Accepted staleness and TTL.
- Scope/security requirements.
- Invalidation or freshness behavior.
- Memory bounds and single-flight behavior.

Item-unit definitions and employee lookups are **initial candidates**, not automatically approved additions.

### 4.4 Freshness protection

WHEN an approved cache serves browsing data, THEN explicit fresh reads and transaction-critical validation SHALL retain their existing correctness guarantees.

No new completed-result cache for Packing SHALL be introduced under this scope.

## 5. Busy-state presentation

### 5.1 Background read failures

WHEN a background grid refresh encounters admission busy, THEN the user SHALL receive an inline recoverable state without duplicate toast notifications for that same refresh.

### 5.2 Notification amplification

WHEN several affected background controls encounter the same admission-busy condition, THEN notifications SHALL be bounded or consolidated within the page/circuit.

The exact aggregation policy SHALL be defined in Design.

### 5.3 Obsolete requests

WHEN a read is cancelled or superseded, THEN it SHALL NOT emit a failure toast for an obsolete user action.

### 5.4 Explicit mutations

WHEN an explicit save or posting operation fails, THEN actionable failure feedback SHALL remain available. Background-read notification changes SHALL NOT suppress mutation failures.

## 6. Preservation requirements

### 6.1 Transaction safety

The change SHALL preserve:

- Synchronous save behavior.
- Existing request classification.
- Existing write-retry restrictions.
- Successful-write versus failed-refresh distinctions.
- Posting validation and mutation invalidation.

### 6.2 Architecture and authorization

The change SHALL preserve:

- Component → feature handler → dispatcher/MediatR → integration boundaries.
- Existing authentication and authorization.
- User/subsidiary isolation.
- Paging, filtering, sorting, saved settings, and selection behavior.
- Existing form and unsaved-change safeguards.

### 6.3 Capacity safeguards

The change SHALL NOT increase concurrency, extend admission deadlines, or redesign permit-held retries without a separately reviewed, evidence-backed decision.

## 7. Verification and release acceptance

### 7.1 Defect characterization

WHEN feasible, THEN regression tests SHALL demonstrate the affected behavior before the fix, verify the correction, and verify unaffected behavior.

Where reproduction is unavailable, the limitation SHALL be documented; no failing-baseline result SHALL be invented.

### 7.2 Caller-level coverage

Tests SHALL exercise affected components and decorators—not only the underlying shared cache.

Coverage SHALL include:

- Failure versus empty success.
- Cancellation through the item picker.
- Independent shared waiters.
- Last-waiter cancellation.
- Cancelled admission.
- Scope isolation.
- Freshness and mutation behavior.
- Background-read notification policy.

### 7.3 Performance claims

WHEN claiming reduced request traffic or latency, THEN the release evidence SHALL include comparable measurements.

Numerical production targets SHALL be agreed after baseline collection and before accepting measurement-gated optimizations. Passing correctness tests alone SHALL NOT establish a production performance improvement.

### 7.4 Release record

The release record SHALL distinguish:

- Correctness fixes verified locally.
- Hosted outcomes verified.
- Performance hypotheses still unconfirmed.
- Deferred optimization decisions.

## In scope

- Residual item-picker outcome and cancellation defects.
- Affected cache-decorator cancellation ownership.
- Targeted dropdown cancellation gaps.
- Measured redundant initialization.
- Busy-notification behavior.
- Operational attribution and cache-candidate evaluation.

## Out of scope

- Redis, distributed admission, SQL ledgers, or background posting workers.
- Database schema changes.
- Write-pipeline or payload redesign.
- Blanket TTL increases or caching all NetSuite responses.
- Speculative SuiteQL rewrites or COUNT-query removal.
- SAP, mobile-client, authentication, or unrelated architectural-debt changes.
- Auto-fulfillment investigation or behavior changes.
