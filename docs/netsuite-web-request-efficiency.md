# NetSuite web reads: implementation evidence and hosted worksheet

Date: 2026-11-23. Specification: [requirements](../.opencode/specs/2026-11-23-netsuite-web-request-efficiency/requirements.md).
Source baseline: `94d90a94d9e116e5bda8dc1985188031fbf05099`.
Working branch: `claude/fix/netsuite-web-request-efficiency`.

## Review and implementation decisions

- Item failures and cancellation now propagate through `ThrowIfUnsuccessful`; zero rows remain a successful result.
- Item reads link grid-intent cancellation to component lifetime. Each invocation owns its linked source; the grid remains the scheduling owner.
- Item search and additional filters enter `PrepareIntent` before grid scope capture. The baseline added them inside the getter, which could incorrectly retain stale rows across searches. Location/subsidiary changes key a new child grid, disposing the previous coordinator.
- Both cached item-grid methods snapshot intent, preserve scalar arguments and freshness, and pass the shared-flight token upstream with a separate waiter token.
- STR item units are the sole dropdown-provider migration. They use `CancellableDataGetter`, forwarding through `IItemsHandler`; their component key includes the item ID.
- `BackgroundRead` action preset suppresses action toasts without altering action outcomes or mutation presets. Item grids own inline feedback. The STR dropdown opts into inline errors and explicit retry.
- Dropdown generation guards cover results, local errors and busy-state completion. Request sources are disposed by their owning invocation after completion, rather than by the next request.
- `IBackgroundReadFeedback` is registered scoped (one Blazor circuit). Its monotonic `TimeProvider` clock enforces one admission-busy warning per ten seconds. Every touched dropdown retains its own recoverable state even if the circuit warning is suppressed.
- Cache logs provide hit/miss/fresh-bypass/join and shared-read IDs. Shared execution opens a logging scope inherited by admission and HTTP logs. Dropdown scopes correlate uncached item-unit reads. Logs added here contain bounded operation/type labels and no filter values, user IDs, keys, tokens or payloads.

### Compatibility-factory inventory

`GridResultCache.GetOrAddAsync` remains a legacy adapter whose factory has no shared-token argument.

| Caller | Finding / disposition |
| --- | --- |
| CachedItemsIntegration (2 grid methods) | Explicit caller token captured in upstream factory; migrated and covered at decorator level. |
| CachedReceivingIntegration (3 remaining compatibility methods) | STR fulfillment discovery/operational verification and line reads need a broader downstream cancellation audit; purchase delivery notes are unsupported. Not added to this bounded caller repair. Existing main receiving grids already use shared-token factories. |
| CachedInventoryAdjustmentIntegration (3 methods), CachedInventoryTransferRequestIntegration (1), CachedSupplierReturnIntegration (2), CachedTripTicketIntegration (2) | Legacy downstream methods do not consistently consume intent cancellation. Recorded as follow-up contract work; no claim that migrating only their adapter would provide end-to-end cancellation. |
| Reference decorators: department, location, school year, subsidiary, transaction/transfer type, vendor, warehouse | Use `NsCacheExtensions`, a different cache contract. No new reference-cache policy or TTL is authorized here. |

### Initialization decision

`ReadLifecycleComponentTests.Default_initialization_does_not_multiply_upstream_item_queries` renders each default ItemDataGrid/QuickDataGrid against a real item decorator and ItemsIntegration with a controllable NetSuite client. Both fixtures observe **one upstream SuiteQL dispatch**, including any cache/single-flight absorption. QuickDataGrid already disables shared-grid settings ownership.

No initialization rewrite is justified by these fixtures. This result covers default settings and an empty dataset; saved-settings, different datasets and hosted lifecycle behavior still require the worksheet below. Multiple callbacks alone are not evidence of multiplied NetSuite requests.

## Local verification

The initial exact Debug web command was blocked by running Web.BlazorServer/Visual Studio DLL locks. Tests/builds were subsequently run in Release for the web; the running application was not stopped. Initial concurrent test builds also encountered a shared output lock; the focused integration command was rerun separately.

| Check | Result |
| --- | --- |
| Pre-change integration command from tasks.md (`GridReadReliabilityTests` or `NetSuiteApiClientServiceResilienceTests`) | 29 passed. |
| Pre-change web suite, Release | 12 failures observed before a 200-second timeout; not a passing baseline. |
| New web `ReadLifecycle` fixtures, Release | 15 passed: picker outcomes/cancellation, rendered stale/scope/empty behavior, dropdown generations/disposal/retry, notification bounds, mutation feedback, default initialization dispatch counts. |
| Integration reliability filter plus `CachedItemsReadLifecycleTests` | 36 passed: actual item decorators, independent/last waiters, snapshot/scalar/user isolation, fresh/invalidation, pre-cancellation; existing admission/retry tests retained. |
| Full integration suite, final `--no-build` preservation run | 917 passed, 1 failed (918 total). `PurchaseOrderListingCategoryFilterTests.Purchase_order_list_query_excludes_custom_closed_status_but_allows_unset_status` expects `t.status IN ('B', 'E')`. That query and test are untouched; this was outside the focused pre-change baseline. |
| Web focused + existing preservation selection, Release `--no-build` | 25 passed. Includes all new read-lifecycle tests plus existing scheduling, stale/scope/empty, disposal, paging/selection, captured filters, fresh first-page, subsidiary-change and write-versus-refresh outcome tests. |
| Full web suite with 30-second inactivity guard | 84 passed, 12 failed, then aborted while `BulkFulfillmentWorkflowTests.Guard_spans_dialog_and_submission_and_selection_follows_outcome` was running. Failures repeat pre-change names: transaction date pickers and print modals. Errors include missing `IGridSettingsService` in existing modal fixtures and missing date controls. This is not a clean full-suite result. |
| Web Release build | Succeeded. `-p:WarningLevel=0` used for concise final output; existing nullable/async/Razor warnings were visible in baseline commands. |
| Solution-root Release build | Tool reported `Unknown: ChildProcess.kill`; no reliable result. Separate affected web-project build succeeded. |
| `graphify update .` | Completed (21,694 nodes). Reported missing optional SQL parser and unsupported/no-symbol files; AST update for changed C# completed. |

Commands used for focused verification:

```powershell
dotnet test "Integration.NS.Tests\Integration.NS.Tests.csproj" --no-restore --filter "FullyQualifiedName~CachedItemsReadLifecycleTests|FullyQualifiedName~GridReadReliabilityTests|FullyQualifiedName~NetSuiteApiClientServiceResilienceTests" --verbosity minimal -p:WarningLevel=0
dotnet test "Web.BlazorServer.Tests\Web.BlazorServer.Tests.csproj" --no-restore -c Release --filter "FullyQualifiedName~ReadLifecycle" --verbosity minimal -p:WarningLevel=0
dotnet build "Web.BlazorServer\Web.BlazorServer.csproj" --no-restore -c Release -p:WarningLevel=0
```

New regression fixtures were executed against the repaired implementation, not run as a failing baseline against the original revision. Source inspection establishes the old wiring defects; no pre-fix failing-test execution is claimed. New test development failures were fixture issues (reflection field/property lookup and bUnit setup), corrected before the passing runs.

## Hosted inventory — pending operator evidence

Responsible role: deployment/IIS operator, with NetSuite account administrator for account entitlement. Specific operator name, environment, target and scale must be assigned before collection. No hosted measurements or load runs were performed in this implementation session.

| Field | Baseline | Candidate | Collection method / owner |
| --- | --- | --- | --- |
| Environment and collection window | Pending | Pending | Operator records host/site and UTC window. |
| Web/API build IDs and previous artifact | Pending | Pending | Deployment artifact manifest, commit and informational version; retain rollback artifact. |
| Host/process count and overlap | Pending | Pending | IIS worker/PID inventory, recycle and deployment event times. Include other API/service processes. |
| Effective per-process concurrency | Pending | Pending | Deployed `NETSUITE_MAX_INFLIGHT_PER_PROCESS`; admission log process budget. Source default is 2, not evidence of deployed configuration. |
| Effective interactive deadline | Pending | Pending | Deployed `NETSUITE_INTERACTIVE_ADMISSION_SECONDS`; admission log. Source default is 10 seconds. |
| Effective HTTP timeout | Pending | Pending | Deployed client configuration and startup inventory. |
| Other consumers of account | Pending | Pending | NetSuite administrator inventories scripts/integrations and their schedules. |
| Verified concurrency entitlement | Unknown | Unknown | NetSuite account administrator confirms account/service-tier entitlement. |
| Approved test target, scale, numeric acceptance targets | Not assigned | Not assigned | Release owner approves before hosted traffic or performance acceptance. |

## Comparable scenario worksheet

Record an opaque run identifier and controlled test identity/scope in an access-controlled evidence location; do not put personal IDs, raw filters or credentials in metric labels. Use identical subsidiary/authorization, filters, sorts, page size, data snapshot, host topology and concurrent activity for each comparison.

| Scenario | Requests/attempts | Queue wait / admission busy | HTTP / retry time | Cache decisions | Browser time / notifications |
| --- | --- | --- | --- | --- | --- |
| Cold page entry | Pending | Pending | Pending | Pending | Pending |
| Warm revisit | Pending | Pending | Pending | Pending | Pending |
| Explicit fresh refresh | Pending | Pending | Pending | Pending | Pending |
| Rapid item search | Pending | Pending | Pending | Pending | Pending |
| Rapid dropdown filtering | Pending | Pending | Pending | Pending | Pending |
| Representative multi-line STR | Pending | Pending | Pending | Pending | Pending |
| Concurrent browsing and normal posting | Pending | Pending | Pending | Pending | Pending |

### Collection procedure

1. Enable structured logging scopes on the existing sink for `GridResultCache`, touched dropdowns and `NetSuiteApiClientService`. Capture `NetSuiteReadId`, bounded entity/operation, PID and deployment build. Logging scopes must actually be included by the hosted provider; otherwise cross-layer correlation remains a gap.
2. Count distinct SuiteQL `TraceId` values with a first HTTP attempt as dispatched business requests. Count all attempt events separately. Cache hits and admission-busy outcomes dispatch no business HTTP request. Count cache miss, fresh bypass and joined flights separately; do not count waiters as requests.
3. Admission logs distinguish `acquired`, `busy`, `cancelled` and elapsed time. Local busy is not upstream 429. Shared-read failure logs classify typed upstream 429, timeout/transport and other failures without message matching. Preserve original transport diagnostics when further investigation is needed, but redact payload-bearing existing logs before sharing evidence.
4. Join permit wait, attempt duration, HTTP total and retry/scheduling wait using the scoped read ID and transport trace ID. A logical page can require more than one request for unaligned paging; retain page size/offset in controlled scenario notes.
5. Use browser DevTools Performance/User Timing to mark the user action and the frame where current rows/options or recoverable error become visible. For search, include the existing 400ms debounce in action-to-visible timing. Blazor SignalR network duration alone is not visible-result latency. Count inline errors, busy warnings and mutation feedback separately.
6. Record successes, cancellations/supersessions, failures and empty successes. Verify cancelled queued work does not later dispatch and that normal posting feedback is still actionable. Do not infer remote termination from local cancellation.

## Additional caching gate

| Candidate | Current evidence | Scope / freshness questions | Decision |
| --- | --- | --- | --- |
| Item units | Frequency, repeated keys, latency and permit contribution unmeasured. | Item ID and full query; authorized scope; conversion-definition change tolerance; validation freshness; invalidation and storage bounds. | Deferred; no completed cache added and no TTL chosen. |
| Employees | Frequency, repeated keys, latency and permit contribution unmeasured. | Authorization/subsidiary visibility, employee changes, accepted staleness, bounded capacity and invalidation. | Deferred; no cache or TTL chosen. |

Review the candidate-specific assessment only after baseline measurements. Packing remains in-flight-only. No admission/concurrency/retry policy changed.

## Release disposition

- Correctness: focused local coverage passes; full-suite blockers above still require triage before a clean release gate.
- Hosted outcomes: unverified. Production attribution, deployed settings, browser timings and rollback artifact are pending operator input.
- Performance: default initialization fixtures show no request multiplier; there is no quantified production latency or request-reduction claim.
- Rollback: operator retains the previous web/API artifacts and matching configuration, redeploys if current-scope data, posting outcomes or cancellation behavior regress, and records the affected build/run. Agree numerical busy/latency rollback thresholds before hosted acceptance.
- Follow-ups: triage existing suite failures/hang; complete hosted worksheet; review broader legacy cancellation contracts separately; approve/reject each caching assessment after measurement.
