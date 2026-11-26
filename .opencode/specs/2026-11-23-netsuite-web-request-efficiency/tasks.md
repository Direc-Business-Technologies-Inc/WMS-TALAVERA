# NetSuite Web Request Efficiency and Busy-Error Reliability

## Phase 3 — Implementation Tasks

- **Date:** 2026-11-23
- **Status:** Confirmed
- **Mode:** BUGFIX with measurement-gated optimization
- **Scope:** Web read lifecycle, integration-cache caller consistency, busy-state presentation, and operational validation
- **Spec:** [Design](./design.md)
- **Requirements:** [Requirements](./requirements.md)
- **Related specifications:**
  - [NetSuite interim optimization requirements](../2026-10-07-netsuite-interim-optimization/requirements.md)
  - [Web fetch optimization requirements](../2026-10-08-web-fetch-optimization/requirements.md)
  - [Web grid refresh reliability requirements](../2026-11-06-web-grid-refresh-reliability/requirements.md)

## Goal

Correct the verified read-lifecycle inconsistencies, reduce obsolete request dispatch where possible, and produce trustworthy evidence for subsequent optimization.

Completion must distinguish:

- **Core correctness complete**
- **Hosted validation complete**
- **Optional optimizations approved and verified**

No production latency improvement is assumed in advance.

## Architecture and technical context

- Web and integration projects target **.NET 8**.
- Components call feature handlers, which dispatch through MediatR to integrations.
- Existing `AppDataGrid` owns grid scheduling and outcomes.
- Existing `GridResultCache.ReadAsync` owns shared-flight cancellation.
- Existing admission and retry policies remain unchanged.
- Existing test projects:
  - `Integration.NS.Tests`: xUnit and WireMock.
  - `Web.BlazorServer.Tests`: xUnit, bUnit, and NSubstitute.

Line references below describe the reviewed baseline; implementers must recheck them before editing.

## Global constraints

- Preserve authentication, authorization, subsidiary isolation, and DTO boundaries.
- Preserve synchronous posting, write-retry restrictions, and mutation invalidation.
- Do not introduce direct component access to NetSuite, repositories, or MediatR.
- Do not block Blazor circuits with synchronous waits.
- Do not change global loading presets in ways that alter untouched consumers.
- Do not introduce Redis, database changes, automatic UI retry loops, or new Packing TTLs.
- Do not increase concurrency or admission deadlines.
- Keep tests deterministic using controlled tasks/barriers where feasible.
- Never commit secrets or sensitive request payloads.
- Specification approval does not itself authorize implementation.

## Phase A — Establish the baseline

### 1. Revalidate source, scope, and existing coverage

**Files:**
- `Web.BlazorServer/Components/Custom/ItemDataGrid.razor.cs:43–132`
- `Web.BlazorServer/Components/Custom/QuickVirtualizedDropdown.razor.cs:62–123`
- `Integration.NS/Implementations/Others/Caching/CachedItemsIntegration.cs:18–33`
- `Integration.NS/Implementations/Others/Caching/GridResultCache.cs:134–236`
- `Shared.Libraries/Utilities/AppAction.cs:38–52`

**Actions:**
1. Confirm the reviewed defects still exist.
2. Inspect current relevant web and integration tests.
3. Inventory compatibility-cache callers that fail to forward shared cancellation.
4. Enumerate dropdown providers proposed for migration.
5. Keep the initial dropdown scope to STR item units unless another affected provider is explicitly added.
6. Identify existing initialization tests before proposing new ones.

**Completion criteria:**
- Each confirmed defect has an exact owning file and test location.
- Unverified candidates are recorded separately.
- No unrelated refactoring enters scope.

_Requirements: 3.5, 4.1, 6.1–6.3, 7.1–7.2._

### 2. Run and record the pre-change test baseline

**Commands:**

```powershell
dotnet test "Integration.NS.Tests\Integration.NS.Tests.csproj" --no-restore --filter "FullyQualifiedName~GridReadReliabilityTests|FullyQualifiedName~NetSuiteApiClientServiceResilienceTests" --verbosity minimal
```

```powershell
dotnet test "Web.BlazorServer.Tests\Web.BlazorServer.Tests.csproj" --no-restore --verbosity minimal
```

**Actions:**
- Record source revision, command, results, and relevant warnings.
- Distinguish pre-existing failures from new regression failures.
- Do not assume the earlier count of 29 remains unchanged.

**Completion criteria:**
- Reproducible baseline recorded.
- Any environment limitation documented without claiming successful verification.

_Requirements: 7.1, 7.4._

### 3. Prepare the hosted evidence worksheet

**Location:** Confirm the appropriate existing documentation location before creating or extending a document.

**Actions:**
- Define fields for deployed builds, process counts, overlap, effective limits, and account consumers.
- Define baseline scenarios from the confirmed design.
- Document collection methods for request counts, admission wait, HTTP duration, cache outcomes, and browser timing.
- Assign an operator or owner for unavailable hosted evidence.

**Completion criteria:**
- Every required measurement has a collection method or an explicitly documented gap.
- No production load generation occurs without target-and-scale approval.

_Requirements: 1.1–1.3, 7.3–7.4._

### Checkpoint A

Proceed when the code/test baseline is established. Missing hosted access does not block local correctness work, but it blocks production performance claims.

## Phase B — Characterize and correct read outcomes

### 4. Add item-picker outcome regression tests

**Production targets:**
- `Web.BlazorServer/Components/Custom/ItemDataGrid.razor.cs:121–132`
- `Shared.Libraries/Utilities/AppAction.cs:48–51`
- `Web.BlazorServer/Components/Shared/Abstraction/AppDataGrid.razor.cs:263–300`

**Test project:** `Web.BlazorServer.Tests`
**Exact test file:** Select during Task 1; extend an existing suitable fixture or add a focused item-picker fixture.

**Test cases:**
1. Admission busy remains busy—not successful empty data.
2. Ordinary failure remains failure.
3. Cancellation remains cancellation.
4. Genuine zero-record success remains successful.
5. Same-scope failure retains stale rows appropriately.
6. Changed-scope failure does not expose previous-scope rows.

**Completion criteria:**
- Defective behavior is demonstrated before the fix where the test surface permits.
- Any characterization limitation is recorded.

_Requirements: 2.1–2.4, 7.1–7.2._

### 5. Correct item-picker failure propagation

**File:** `Web.BlazorServer/Components/Custom/ItemDataGrid.razor.cs:117–132`

**Current → target:**
- Failed action → empty result **becomes** preserved action failure.
- Cancelled action → empty result **becomes** propagated cancellation.

**Actions:**
- Use `ThrowIfUnsuccessful()`.
- Remove or rethrow from cancellation-to-empty handling.
- Preserve valid successful empty results.
- Leave the shared grid responsible for refresh-state classification.

**Completion criteria:**
- Task 4 tests pass.
- No failure path fabricates successful data.
- No transaction behavior changes.

_Requirements: 2.1–2.4, 6.1._

## Phase C — Correct cancellation ownership

### 6. Add decorator-level shared-cancellation tests

**Files:**
- `Integration.NS/Implementations/Others/Caching/CachedItemsIntegration.cs:18–24`
- Existing reference coverage: `Integration.NS.Tests/Implementations/Caching/GridReadReliabilityTests.cs:62–97`

**Actions:**
- Exercise actual affected decorators, not only `ReadAsync`.
- Cover both general and location-scoped item reads.
- Test:
  1. One waiter cancels; another succeeds.
  2. Last waiter cancels; upstream token is cancelled.
  3. An unrelated caller cannot join another scope’s flight.
  4. Inputs do not change after snapshotting.
  5. A cancelled queued read never dispatches after capacity returns.

**Completion criteria:**
- Tests expose the caller-wiring mismatch where feasible.
- Existing cache-level tests remain unchanged or strengthened.

_Requirements: 3.2–3.4, 6.2, 7.1–7.2._

### 7. Migrate affected decorators to shared-token factories

**Initial file:** `Integration.NS/Implementations/Others/Caching/CachedItemsIntegration.cs:18–24`

**Reference pattern:** `Integration.NS/Implementations/Others/Caching/CachedReceivingIntegration.cs:32–43`

**Actions:**
- Replace affected compatibility-wrapper calls with `ReadAsync`.
- Snapshot business intent.
- Pass caller cancellation as the waiter token.
- Pass shared-flight cancellation to the upstream operation.
- Preserve scalar key arguments, scope, policy, and entity generation.
- Extend only to additional callers verified in Task 1.

**Completion criteria:**
- Task 6 tests pass.
- First-caller cancellation cannot cancel another active waiter.
- No cache-key isolation or freshness regression.

_Requirements: 3.2–3.4, 4.4, 6.1–6.2._

### 8. Connect item-picker cancellation to the shared grid

**Files:**
- `Web.BlazorServer/Components/Custom/ItemDataGrid.razor.cs:31–51,105–113`
- Shared contract: `Web.BlazorServer/Components/Shared/Abstraction/AppDataGrid.razor.cs:229–251`

**Actions:**
- Link request cancellation to grid intent and component disposal.
- Avoid a second scheduling coordinator.
- Preserve existing debounce and Enter behavior.
- Verify supersession and disposal independently.
- Manage token-source ownership without disposing resources still used by active work.

**Completion criteria:**
- Superseding a request cancels the old caller before a new getter is required to start.
- Disposed components cannot publish late results.
- The newest request remains unaffected by older completion.

_Requirements: 3.1, 5.3, 6.2, 7.2._

### 9. Migrate the STR item-unit dropdown

**Files:**
- `Web.BlazorServer/Components/Custom/QuickVirtualizedDropdown.razor.cs:26–33,62–123`
- `Web.BlazorServer/Components/Pages/Transaction/StockTransferRequest/Components/STRForm.razor:242`
- `Web.BlazorServer/Components/Pages/Transaction/StockTransferRequest/Components/STRForm.razor.cs:341–345`
- `Web.BlazorServer/Handlers/Implementations/Others/ItemsHandler.cs:33–38`

**Actions:**
- Wire `CancellableDataGetter`.
- Forward cancellation through `ItemUnitProvider` to the existing handler.
- Preserve the legacy provider contract for untouched consumers.
- Protect result, error, and busy-state publication using the current request generation.
- Remove redundant busy writes in the touched path where the action factory already owns them.

**Completion criteria:**
- Superseded/disposed providers receive cancellation.
- Old completion cannot overwrite new data or clear a newer busy state.
- No broad busy-service rewrite is introduced.

_Requirements: 3.5, 5.3, 6.2, 7.2._

### Checkpoint B

Run relevant integration and web tests. Verify outcome honesty, cancellation ownership, freshness, and scope isolation before proceeding to feedback changes.

## Phase D — Make background-read feedback recoverable

### 10. Introduce an opt-in background-read feedback policy

**Files:**
- `Web.BlazorServer/Defaults/AppActionOptionPresets.cs:7–31`
- `Web.BlazorServer/Services/Implementation/AppActionFactory.cs:48–60`
- `Shared.Libraries/Utilities/AppAction.cs:79–85`

**Actions:**
- Extend existing options/presets rather than changing global loading defaults.
- Allow touched background-read callers to own failure presentation.
- Ensure cancellations remain silent.
- Preserve explicit mutation success/failure notifications.
- Use typed outcomes; do not detect busy errors by message text.

**Completion criteria:**
- Existing untouched action behavior remains unchanged.
- Failed background actions remain failed even when no toast is emitted.
- Mutation-feedback preservation tests pass.

_Requirements: 5.1, 5.3–5.4, 6.1._

### 11. Apply inline grid and dropdown recovery behavior

**Files:**
- `Web.BlazorServer/Components/Custom/ItemDataGrid.razor.cs`
- `Web.BlazorServer/Components/Custom/QuickVirtualizedDropdown.razor.cs`
- Dropdown markup file and test fixture: verify exact locations before editing.
- Existing grid error presentation: `Web.BlazorServer/Components/Shared/Abstraction/AppDataGrid.razor.cs:279–295`

**Actions:**
- Use the new policy on touched grid reads.
- Reuse grid stale/error presentation.
- Add a local dropdown failure state and explicit retry affordance.
- Prevent failure from appearing as a valid “no options” result.
- Suppress obsolete-request feedback before publication.

**Completion criteria:**
- Grid busy produces inline recovery without a duplicate action toast.
- Dropdown failure is distinguishable from a valid empty result.
- Retry uses the current input and scope.
- No automatic retry loop is added.

_Requirements: 2.3–2.4, 5.1–5.3._

### 12. Add circuit-scoped busy-warning suppression

**Location:** Select the smallest suitable existing service/DI extension point during implementation; do not assume a process-global service.

**Actions:**
- Implement the confirmed 10-second suppression window for touched dropdown admission-busy warnings.
- Use a controllable clock/time source for tests.
- Keep suppression separate from request execution and error logging.
- Scope state per Blazor circuit.

**Completion criteria:**
- Repeated qualifying failures within the window produce at most one warning.
- A later qualifying failure can notify after the window.
- Separate circuits do not suppress one another.
- No mutation failures are suppressed.
- No errors are cached and no requests are delayed.

_Requirements: 5.2–5.4, 6.2, 7.2._

## Phase E — Verify efficiency before changing it

### 13. Complete targeted diagnostics

**Files:**
- Existing admission/HTTP logging: `Integration.NS/Services/NetSuiteApiClientService.cs:143–164,458–524`
- Cache decisions: `Integration.NS/Implementations/Others/Caching/GridResultCache.cs:145–215`
- Touched component lifecycle paths.

**Actions:**
- Reuse existing logs where sufficient.
- Add missing operation correlation and cache-outcome diagnostics.
- Distinguish local admission, upstream status, and caller cancellation.
- Keep labels bounded and exclude sensitive inputs.
- Document how to obtain browser timing.

**Completion criteria:**
- A representative read can be followed from caller outcome through cache/admission/HTTP phases.
- No duplicate logging framework or high-cardinality metric scheme is introduced.

_Requirements: 1.2–1.3, 7.3–7.4._

### 14. Investigate redundant initialization

**Candidate files:**
- `Web.BlazorServer/Components/Custom/ItemDataGrid.razor.cs:34–40,208–215`
- `Web.BlazorServer/Components/Shared/Abstraction/AppDataGrid.razor.cs:429–435`
- `Web.BlazorServer/Components/Custom/QuickDataGrid.razor` and its code-behind; revalidate current initialization paths.

**Actions:**
1. Count actual upstream dispatches.
2. Reproduce initial callback ordering.
3. Account for cache hits and shared flights.
4. Consolidate ownership only if redundant equivalent dispatch is proven.
5. Preserve saved settings and readiness behavior.

**Completion criteria:**
- Either:
  - A verified duplicate is removed with a regression test, or
  - Evidence shows no change is warranted, and the candidate is closed.
- No duplicate-request claim is based solely on multiple callbacks.

_Requirements: 4.1–4.2, 6.2, 7.3._

### Checkpoint C

Core correctness may be considered locally complete when its regression suite passes. Performance acceptance remains pending until hosted evidence is collected.

## Phase F — Validate and release

### 15. Run preservation and build checks

Run each command separately:

```powershell
dotnet build "Web.BlazorServer\Web.BlazorServer.csproj" --no-restore
```

```powershell
dotnet test "Integration.NS.Tests\Integration.NS.Tests.csproj" --no-restore --verbosity minimal
```

```powershell
dotnet test "Web.BlazorServer.Tests\Web.BlazorServer.Tests.csproj" --no-restore --verbosity minimal
```

**Actions:**
- Verify write retry, fresh-read behavior, invalidation, identity isolation, settings, paging, and selection.
- Review the final diff for unrelated changes.
- Follow repository instructions to refresh Graphify after any later code implementation; this planning phase does not modify code.

**Completion criteria:**
- Results and limitations recorded.
- No unexplained regression is accepted.
- Passing tests are not presented as proof of production speed improvement.

_Requirements: 6.1–6.3, 7.1–7.4._

### 16. Execute hosted comparison and publish the release evidence

**Actions:**
- Record deployed candidate identifiers and effective settings.
- Run the approved baseline scenarios at comparable scale.
- Compare:
  - Dispatched requests.
  - Admission-busy outcomes and queue waits.
  - HTTP attempts and duration.
  - Cache outcomes.
  - Browser-visible latency.
  - Notification counts.
- Separate reduced toast noise from reduced request demand.
- Record rollback criteria and the previously deployed artifact.
- Do not disable safety checks or raise limits as an incident workaround under this task.

**Completion criteria:**
- Correctness and hosted-performance status reported independently.
- Unknowns and incomplete measurements remain explicit.
- Any improvement claim is supported by comparable evidence.

_Requirements: 1.1–1.3, 6.3, 7.3–7.4._

## Optional Phase G — Additional caching

### 17. Assess item-unit and employee lookup caching

**Files:**
- `Integration.NS/Implementations/Others/Caching/CachedItemsIntegration.cs:26–33`
- `Integration.NS/Implementations/Others/ItemsIntegration.cs:156–172`
- `Integration.NS/Implementations/Others/EmployeeIntegration.cs:14–38`

**Actions:**
- Measure frequency, repeated keys, latency, and permit contribution.
- Document scope, authorization, staleness, bounded capacity, single-flight, and invalidation.
- Compare expected benefit with the measured bottleneck.
- Recommend approval or rejection for each candidate.

**Completion criteria:**
- A reviewed assessment exists for each candidate.
- No TTL or capacity value is selected without justification.
- Rejection is an acceptable outcome.

_Requirements: 4.3–4.4, 7.3._

### 18. Implement an approved caching addendum only

**Gate:** Requires separate approval of the candidate-specific design.

**Actions:**
- Implement only the approved cache and parameters.
- Add correctness, isolation, cancellation, bounded-storage, and freshness tests.
- Repeat the relevant hosted comparison.

**Completion criteria:**
- Benefit is demonstrated against the agreed baseline and target.
- No inventory/posting validation or Packing freshness regression occurs.

_Requirements: 4.3–4.4, 6.1–6.2, 7.2–7.4._

## Final acceptance checklist

### Implementation record (2026-11-23)

See [implementation evidence and hosted worksheet](../../../docs/netsuite-web-request-efficiency.md) for source review, test commands/results, compatibility-caller inventory and pending hosted acceptance. Local correctness work and the initial default-initialization assessment are implemented. Full-suite release gates remain blocked by the recorded test failures/hang; hosted comparisons and optional caching approval remain pending.


- [x] Failures and cancellations never become successful empty results on the repaired paths.
- [x] Item-picker cancellation follows grid intent and component lifetime.
- [x] Shared item waiters retain independent cancellation.
- [x] Last-item-waiter cancellation reaches upstream.
- [x] Touched dropdowns forward cancellation and reject obsolete feedback.
- [x] Touched background-read errors are recoverable without notification amplification.
- [x] Mutation, authorization and freshness policies remain unchanged; focused preservation tests pass.
- [x] Tests and build results, including full-suite blockers, are recorded.
- [ ] Hosted comparison and deployment inventory collected (pending operator evidence).
- [x] Unverified production hypotheses and local facts are distinguished in the release record.
- [x] Additional caching remains separately gated.
