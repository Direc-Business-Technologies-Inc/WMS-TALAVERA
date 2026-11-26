# NetSuite Web Request Efficiency and Busy-Error Reliability

## Phase 2 — Design

- **Date:** 2026-11-23
- **Status:** Confirmed
- **Mode:** BUGFIX with measurement-gated optimization
- **Scope:** Web read lifecycle, integration-cache caller consistency, busy-state presentation, and operational validation
- **Related:**
  - [NetSuite interim optimization requirements](../2026-10-07-netsuite-interim-optimization/requirements.md)
  - [Web fetch optimization requirements](../2026-10-08-web-fetch-optimization/requirements.md)
  - [Web grid refresh reliability requirements](../2026-11-06-web-grid-refresh-reliability/requirements.md)
- **Companion documents:** [Requirements](./requirements.md), [Tasks](./tasks.md)

## 1. Problem and evidence boundaries

There are two separate problems:

1. **Confirmed correctness defects**
   - Item-picker failures/cancellations can become successful empty results.
   - Item-picker cancellation does not follow the shared grid’s token.
   - Some cache decorators do not use shared-flight cancellation correctly.
   - Legacy dropdown providers cannot receive cancellation.

2. **Unattributed production saturation**
   - Busy admission is a verified mechanism.
   - Its recent frequency increase has not been attributed to particular operations, deployed builds, process counts, or upstream latency.

**Design consequence:** correctness changes can proceed with deterministic tests. Performance changes require baseline evidence and a separate acceptance checkpoint.

_Requirements: 1.1–1.3, 2.1–2.4, 3.1–3.5, 7.1–7.4._

## 2. What already exists

Paths below are relative to the repository root.

### 2.1 Shared grid coordination

`Web.BlazorServer/Components/Shared/Abstraction/AppDataGrid.razor.cs:195–309`

Already provides:

- One active load and newest pending load.
- Intent snapshots and generation checks.
- Cancellation of superseded reads.
- Busy, cancelled, failed, and successful outcomes.
- Same-scope stale-row handling.

**Retain this as the grid-state owner.**

### 2.2 Shared-flight cache

`Integration.NS/Implementations/Others/Caching/GridResultCache.cs:145–236`

Already provides:

- Equivalent-request sharing.
- Independent waiter cancellation.
- Last-waiter upstream cancellation.
- Fresh-read policy and generation-aware keys.

The older `GetOrAddAsync` adapter discards the shared token:

`Integration.NS/Implementations/Others/Caching/GridResultCache.cs:134–142`

**Correct affected callers rather than replacing the cache.**

### 2.3 Existing reference implementation

`Integration.NS/Implementations/Others/Caching/CachedReceivingIntegration.cs:32–43`

Already demonstrates:

- Snapshotting caller intent.
- Using `ReadAsync`.
- Attaching the shared token to an upstream-specific intent.

**Use this pattern where applicable.**

### 2.4 Handler cancellation support

`Web.BlazorServer/Handlers/Implementations/Others/ItemsHandler.cs:17–38`

Already accepts and forwards cancellation through MediatR for item grids and item units.

**Do not introduce direct integration access from components.**

### 2.5 Admission and retries

- Admission: `Integration.NS/Services/NetSuiteApiClientService.cs:131–164`
- Permit ownership: `Integration.NS/Services/NetSuiteApiClientService.cs:474–516`
- Retry policies: `Integration.NS/Resilience/NetSuitePipelines.cs:60–85`

**Preserve these policies in this scope.**

### 2.6 Action feedback

- `Web.BlazorServer/Defaults/AppActionOptionPresets.cs:7–13` enables failure toasts for loading actions.
- `Web.BlazorServer/Services/Implementation/AppActionFactory.cs:48–60` suppresses cancellation but immediately toasts other failures.

**Add an explicit background-read feedback policy without changing mutation defaults.**

### What changes—and what does not

**Changes:**
- Affected callers’ cancellation and outcome handling.
- Targeted background-read feedback.
- Proven redundant initialization.
- Diagnostics and operational acceptance evidence.

**Unchanged:**
- Core grid coordinator.
- Cache identity/freshness architecture.
- Posting behavior and retry safety.
- Database schema and external API contracts.
- Packing’s in-flight-only result sharing.

## 3. Decision record

### Decision A — Repair existing boundaries

Use the existing component → handler → MediatR → integration path.

**Why:** the required cancellation contracts already exist in important paths; adding another service or request framework would create unnecessary complexity.

_Requirements: 3.1–3.5, 6.2._

### Decision B — Separate read results from notifications

The shared grid owns read outcomes. A targeted feedback policy controls whether an action emits a notification.

**Why:** suppressing a toast must not convert failure into success, and truthful failure must not automatically produce duplicate UI feedback.

_Requirements: 2.1–2.4, 5.1–5.4._

### Decision C — No automatic retry loop in components

Retain existing transport retries. Inline retry remains an explicit user action.

**Why:** adding component retries on top of transport retries can multiply requests during overload.

_Requirements: 5.1, 6.1, 6.3._

### Decision D — Additional caching is conditional

Evaluate item units and employee lookups, but do not enable new caches merely because they are uncached.

**Why:** request frequency, repeated-key rate, staleness tolerance, and upstream cost determine value.

_Requirements: 4.3–4.4, 7.3._

## 4. Intended request flow

```mermaid
sequenceDiagram
    participant U as User
    participant G as Shared grid / dropdown
    participant H as Feature handler + MediatR
    participant C as Integration cache
    participant A as Admission gate
    participant N as NetSuite

    U->>G: Search, filter, or refresh
    G->>G: Snapshot input and supersede old caller
    G->>H: Read with caller cancellation
    H->>C: Scoped read

    alt Eligible completed cache hit
        C-->>G: Successful result
    else Cache miss / fresh read
        C->>C: Join or create shared flight
        C->>A: Upstream read with shared cancellation
        alt Admission acquired
            A->>N: Dispatch business request
            N-->>C: Result or upstream failure
            C-->>G: Result or preserved exception
        else Admission expires
            A-->>G: Typed admission-busy failure
        end
    end

    G->>G: Publish only current applicable outcome
    G-->>U: Rows, genuine empty result, or recoverable error
```

Cancelling one caller ends that caller’s wait. It cancels upstream work only when no shared waiters remain.

## 5. Component and contract changes

### 5.1 Item picker

**Owner:** `Web.BlazorServer/Components/Custom/ItemDataGrid.razor.cs`

**Current-to-target changes:**

1. Replace the independent request token with cancellation linked to:
   - The shared grid intent.
   - Component disposal.
2. Preserve the existing search debounce.
3. Propagate unsuccessful action results with `ThrowIfUnsuccessful()`.
4. Remove cancellation-to-empty-success handling.
5. Use background-read feedback so the shared grid owns refresh errors.
6. Keep request input stable for the duration of the operation.

Disposal must cancel work before releasing token resources. Avoid introducing a second latest-wins coordinator.

_Requirements: 2.1–2.4, 3.1, 5.1, 5.3._

### 5.2 Cache decorators

**Initial owner:** `Integration.NS/Implementations/Others/Caching/CachedItemsIntegration.cs:18–24`

**Target:**

- Snapshot intent before key construction and dispatch.
- Use `GridResultCache.ReadAsync`.
- Pass the shared-flight token—not the first caller’s token—to the underlying operation.
- Continue passing each caller’s token as its waiter token.
- Preserve entity name, scalar arguments, user scope, freshness, and generation behavior.

Other compatibility-wrapper callers will be inventoried. Only verified affected paths enter the implementation scope.

_Requirements: 3.2–3.4, 6.1–6.2._

### 5.3 Dropdown cancellation

**Owners:**
- `Web.BlazorServer/Components/Custom/QuickVirtualizedDropdown.razor.cs:26–33,62–108`
- Initial consumer: STR item-unit provider at `Web.BlazorServer/Components/Pages/Transaction/StockTransferRequest/Components/STRForm.razor.cs:341–345`

**Target:**

- Migrate the STR item-unit provider to `CancellableDataGetter`.
- Forward its token to `ItemsHandler.GetItemUnits`.
- Keep legacy `DataGetter` compatibility for untouched consumers.
- Check request generation/cancellation before publishing results **or feedback**.
- Ensure an older completion cannot clear the loading indicator of a newer request.

Generation-aware busy handling is limited to the touched component; no application-wide busy-service redesign is proposed.

_Requirements: 3.5, 5.2–5.3, 6.2._

### 5.4 Feedback policy

Introduce an explicit opt-in background-read policy within the existing action/options system.

**Policy:**

- **Grid background reads:** no action-factory failure toast; grid renders its error.
- **Touched dropdown reads:** local recoverable error state and retry affordance.
- **Admission busy across touched dropdowns:** at most one warning per Blazor circuit within a **10-second suppression window**.
- **Cancelled/superseded reads:** no failure notification.
- **Explicit mutations:** existing feedback remains unchanged.

The suppression window affects notifications only. It must not delay requests, cache errors, or suppress logging.

Any suppression state is circuit-scoped, never a process-global flag. Failure presentation must use typed outcomes, not string matching.

_Requirements: 5.1–5.4._

### 5.5 Initialization ownership

Do not rewrite initialization based on suspicion alone.

For each candidate:

1. Count actual dispatched requests.
2. Reproduce callback ordering.
3. Verify whether cache/single-flight already absorbs duplication.
4. Consolidate settings/readiness initialization only when redundant dispatch is demonstrated.

Preserve saved filters, sorting, paging, and selected rows.

_Requirements: 4.1–4.2, 6.2._

## 6. Diagnostics and measurement design

Reuse existing logging infrastructure; do not introduce a new monitoring platform.

### Diagnostic dimensions

For targeted operations, correlate:

- Operation and logical-read correlation identifier.
- Process/build identifier.
- Admission outcome and elapsed wait.
- HTTP attempts and duration.
- Retry/scheduling gap.
- Cache hit, miss, fresh bypass, or joined flight.
- Caller cancellation/supersession.
- Final read outcome.

Use bounded operation labels. Do not put raw filters, user IDs, tokens, or full cache keys into metric labels.

### Hosted baseline scenarios

Capture comparable runs for:

1. Cold page entry.
2. Warm page revisit.
3. Explicit fresh refresh.
4. Rapid item searching.
5. Rapid dropdown filtering.
6. A representative multi-line STR form.
7. Representative concurrent browsing and normal posting.

Record browser-visible timing separately from server completion.

**No production load generation without an approved target and scale.**

_Requirements: 1.1–1.3, 7.3–7.4._

## 7. Additional caching decision gate

A candidate proceeds only after its assessment is reviewed.

### Required assessment

- Measured upstream requests and repeated keys.
- Benefit relative to the actual bottleneck.
- Full scope/key definition.
- Accepted staleness.
- Bounded storage.
- In-flight deduplication.
- Freshness/invalidation behavior.
- Failure and cancellation semantics.

### Candidate-specific constraints

- **Item units:** preserve item-specific conversion definitions and transaction validation.
- **Employees:** verify authorization, subsidiary visibility, and consequences of employee changes before caching.
- **Packing:** no completed-result TTL.
- **Inventory/posting eligibility:** no new stale-data dependency.

TTL and capacity values are deliberately unresolved until this gate. A new cache requires a reviewed design addendum rather than an implementer choosing arbitrary defaults.

_Requirements: 4.3–4.4, 6.1._

## 8. Correctness properties

1. **Failure honesty:** a failed read never becomes successful empty data.
   _Requirements: 2.1, 2.3._

2. **Cancellation honesty:** cancelled reads do not publish success or failure notifications.
   _Requirements: 2.2, 5.3._

3. **Latest-applicable publication:** only the current generation and scope may update visible results or feedback.
   _Requirements: 2.4, 3.1, 5.3._

4. **Waiter independence:** cancelling one waiter does not cancel another active waiter’s upstream operation.
   _Requirements: 3.2._

5. **Last-waiter termination signal:** when the last waiter leaves, upstream cancellation is signalled; cancelled queued work never dispatches afterward.
   _Requirements: 3.3–3.4._

6. **Scope isolation:** unrelated authorization/subsidiary scopes do not share protected results.
   _Requirements: 4.4, 6.2._

7. **Freshness preservation:** explicit fresh reads and successful mutation invalidation retain existing semantics.
   _Requirements: 4.4, 6.1._

8. **Notification boundedness:** background grid failures do not duplicate inline errors with toasts; touched dropdown busy warnings respect the circuit suppression window.
   _Requirements: 5.1–5.2._

9. **Mutation preservation:** read-path changes do not change write classification, retry behavior, or posting outcomes.
   _Requirements: 5.4, 6.1, 6.3._

## 9. Validation strategy

### Defect characterization

Before changing code, add focused failing tests where feasible for:

- Item failure becoming empty success.
- Intent cancellation failing to reach the item request.
- Cache decorator first-waiter cancellation affecting another waiter.
- Obsolete dropdown failure emitting feedback.

Use controlled tasks/barriers rather than timing-sensitive sleeps. Document any test that cannot reproduce the old behavior.

### Integration tests

Use `Integration.NS.Tests`:

- Exercise actual decorators around controllable upstream dependencies.
- Retain admission and permit-ownership coverage.
- Verify independent and last-waiter cancellation.
- Verify scope, fresh reads, and invalidation.
- Verify write-retry preservation.

### Component tests

Use existing `Web.BlazorServer.Tests` with bUnit:

- Failure, cancellation, genuine empty success.
- Latest-generation publication.
- Same-scope stale rows and changed-scope isolation.
- Dropdown cancellation, busy state, and retry presentation.
- Notification suppression and circuit isolation.
- Initialization request counts where reproducible.

### Property-based testing assessment

**NOT APPLICABLE as a required new testing framework.**

Deterministic barrier-driven concurrency tests and parameterized outcome/scope cases directly cover these defects. Introducing a property-testing dependency is unnecessary for this bounded patch.

### Hosted acceptance

- Confirm deployed builds and effective capacity settings.
- Compare identical baseline and candidate scenarios.
- Accept correctness separately from performance.
- Make no quantified improvement claim without comparable measurements.

_Requirements: 7.1–7.4._

## 10. Accepted consequences and exclusions

### Accepted trade-offs

- More truthful failures may initially make inline errors more visible.
- Cancellation improves local efficiency but cannot guarantee remote execution stops.
- Reduced toast volume does not itself prove lower NetSuite demand.
- Correctness fixes may ship without new caching if measurements do not justify it.

### Excluded

- Database/schema changes.
- Redis or account-wide distributed scheduling.
- Admission/concurrency increases.
- Retry redesign.
- New Packing completed-result caching.
- Write-pipeline changes, SAP/mobile changes, auto-fulfillment work, or unrelated debt cleanup.

## 11. Design verification checklist

- [ ] Requirements mapped to every changed responsibility.
- [ ] Failure and cancellation remain distinct from empty success.
- [ ] Shared-flight token ownership preserved end to end.
- [ ] Notification state isolated to the appropriate UI scope.
- [ ] Mutation feedback and write safety unchanged.
- [ ] No speculative cache TTLs or capacity changes.
- [ ] Caller-level regression tests identified.
- [ ] Hosted evidence and unverified hypotheses clearly separated.
