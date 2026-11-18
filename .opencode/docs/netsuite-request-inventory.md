# NetSuite Request Inventory

## Scope and how to read this

This is a source-level inventory of outbound NetSuite traffic implemented in
`Integration.NS`, plus the user-facing trigger flow for Packing. It is not a
production network capture: actual calls vary with user actions, cache state,
pagination, retries, enabled feature flags, and NetSuite responses.

The WMS sends requests through `INetSuiteApiClientService` and the
`Integration.NS` implementations. In general:

- A SuiteQL read is an HTTP `POST` to NetSuite's SuiteQL REST endpoint. The HTTP
  method is POST, but the client classifies SuiteQL as a read.
- A query execution is usually one NetSuite request. `ExecuteWithPaging` uses
  two sequential requests when the requested offset is not a multiple of the
  page size. Explicit read-all loops issue one request per page.
- Grid reads may be served by the in-process, user-scoped, 60-second grid
  cache. Identical concurrent misses can share one query. Detail reads and
  writes should not be assumed cached.
- Retries can mean more HTTP attempts than logical requests. The resilience
  pipeline runs while holding a request permit.
- WMS-to-NetSuite request counts below exclude calls from browser navigation,
  Blazor transport, SAP, and the WMS database, unless called out separately.

## Request gate and traffic that bypasses it

`NetSuiteApiClientService` uses one static `SemaphoreSlim` for its OAuth2 and
OAuth1 API paths. Its default budget is **2 in-flight requests per application
process**, overridden at process start by `NETSUITE_MAX_INFLIGHT_PER_PROCESS`
(minimum 1). The source's stated deployment assumption is two application
hosts, giving a default application budget of four across those hosts; this is
not an account-wide distributed limiter, and other NetSuite integrations can
consume the remaining account capacity.

The gate covers SuiteQL, REST record API, and RESTlet requests made through
`MakeRequest` / `MakeRequestOAuth1`. It does **not** make the limit account-wide.
OAuth2 access-token refresh is a separate HTTP POST and is serialized by a
token-refresh semaphore, not the NetSuite request semaphore. The browser
printout links built by `NetSuitePrint` go directly to NetSuite, so they bypass
the WMS client gate; confirm with NetSuite whether those scriptlet requests use
the same concurrency bucket as the REST traffic.

The service logs SuiteQL trace IDs, permit wait, request time, and retry
attempts. Packing also logs list/count operation duration and status. These
logs help identify latency and retries, but a SuiteQL trace ID is not yet a
single end-to-end UI-click correlation ID.

## Packing: what happens per navigation and click

The page has three tabs: **Stock Transfer Request**, **Returns**, and
**Returns to Supplier**. `RadzenTabs` defaults to server rendering in the
installed Radzen version, so only the active tab's content is initially
rendered. `PackingPage` itself only selects/reroutes the tab; the active grid's
first load is what calls NetSuite.

### First entry to one Packing tab

On a cold grid-cache miss, loading one active tab makes:

1. **One SuiteQL list request** for the selected tab's grid page.
2. **One separate SuiteQL aggregate request** for the For Printing / Printed
   counts, started after the first grid data load.

So a first visit is normally **2 backend NetSuite requests**, not a request
from the route navigation itself. The row query includes each row's print
counts, while the separate aggregate query calculates totals across the
matching fulfillment set. A cached list can reduce this to one request; the
aggregate count is not retained as a completed cache entry.

| Packing tab | Initial grid query |
|---|---|
| Stock Transfer Request | `GetPackingStockTransferRequestList` |
| Returns | `GetPackingReturnsList` |
| Returns to Supplier | `GetPackingVendorReturnAuthorizationsList` |

### Common Packing interactions

| User action | NetSuite traffic from the WMS |
|---|---|
| Select **For Printing / Printed / All** | Reloads the filtered grid: normally one SuiteQL request on a cache miss. The Packing tabs explicitly set `RefreshCountsOnSelect=false`, so selecting a print-status tab does **not** also reload the aggregate counts. |
| Change page, sort, or grid filters | A new grid intent may trigger a SuiteQL read. Ordinarily one per page; a non-page-aligned offset can cause two sequential reads. An identical cached intent can avoid the call. |
| Apply a date range | Reloads the grid using the selected date range. No print-status total request is sent. |
| Click Sync | Reloads the grid only, subject to the grid cache. |
| Open a transaction row | One header SuiteQL query, then one line-grid SuiteQL query after the header loads: normally two requests. |
| Open a multi-label print selector | One SuiteQL query for the transaction's matching item fulfillments per 1,000-row page. The dialog uses `Take=1000` and loops for larger results. |
| Print a single fulfillment from its row | The browser opens the direct NetSuite printout. Separately, the WMS PATCHes the printed marker once and refreshes the parent grid: normally **2 backend NetSuite calls** on misses, plus the direct browser print request. |
| Print a fulfillment inside the selector | The same direct printout and one-call printed-marker update, followed by a selector-list reload and parent-grid refresh: normally **3 backend NetSuite calls** on misses, plus the direct browser print request. |

Print actions no longer read or increment a numeric count. They PATCH the existing
NetSuite field to `1` as an idempotent printed marker. The Printed / For Printing
filters and their existing null/zero versus one-or-more conditions remain unchanged.
The Printed / For Printing / All tabs remain, and still filter the grid using
the existing NetSuite printed marker. The numeric totals beside the tabs and
their refresh requests have been removed.

### Print-status behavior across transaction screens

| Screens | Initial print-status total requests | Status-tab click |
|---|---:|---|
| Packing (all 3 tabs) | 0 | Reloads the filtered grid |
| Receiving: Purchase Orders, Transfer Orders, Returns | 0 | Reloads the filtered grid |
| Stock Transfer Request, Supplier Return, Trip Ticket | 0 | Reloads the filtered grid |

The grid still loads its own rows and may use normal paging/count queries to
show the grid's overall result count. Those are independent of the removed
Printed / For Printing tab totals.

### Packing read/write operations

Each Packing tab has three distinct read shapes:

- Grid list.
- Selected transaction header.
- Selected transaction item lines.

There are also item-fulfillment label-list reads and a trip-ticket-exemption lookup used by
the corresponding post commands. These are separate NetSuite requests; they
are not additional calls made simply by navigating to the Packing route.

Submitting a Packing fulfillment is separate from loading the page. It can
re-read the source order's current line state before posting. For Stock
Transfer Request fulfillment, the line-state read pages at 1,000 rows, and
the optional transform-preview check is controlled by a feature flag (off by
default). The normal path then creates the fulfillment; the optional RESTlet
path performs its own validation reads before the RESTlet write. Returns and
Vendor Return Authorization fulfillment use their respective write paths.
Exact counts depend on those flags, page count, and validation outcome.

## Other NetSuite-facing operations by module

These are the public NetSuite integration operations discovered under
`Integration.NS`. A page load, grid interaction, dropdown, or submit triggers
the corresponding operation only when the UI/use case calls it. Lists and
lookups are reads; create/update/approval/post methods are writes. A logical
operation may contain more than one HTTP call, particularly when it performs
validation reads before a write.

### Reference and supporting data

- **Business accounts:** `GetBusinessAccountsAsync`.
- **Customers:** `GetCustomersListAsync`.
- **Departments:** `GetDepartmentsList`.
- **Employees:** `GetEmployeesListAsync`.
- **Inventory:** `GetInventoryBalance`, `GetInventoryDetails`,
  `GetInventoryStatus`.
- **Items:** `GetItem`, `GetItemsDataGridAsync`,
  `GetItemsByLocationDataGridAsync`, `GetItemUnits`.
- **Locations:** `GetLocationsAsync`, `GetLocationsBySubsidiaryAsync`,
  `GetSublocationsOfLocationAsync`, `GetCurrentUserAllowedLocations`,
  `GetUserAllowedLocations`, `GetLocation`, `GetParentLocation`,
  `GetLocationBinsAsync`.
- **Subsidiaries:** `GetSubsidiariesAsync`, `GetSubsidiaryAsync`,
  `GetSubsidiariesByCustomerAsync`, `GetSubsidiariesByVendorAsync`,
  `GetChildSubsidiariesAsync`.
- **Vendors:** `GetVendorsListAsync`, `GetVendorsBySubsidiaryListAsync`,
  `GetTradeVendorsListAsync`, `GetTradeVendorsBySubsidiaryListAsync`,
  `GetNonTradeVendorsListAsync`, `GetNonTradeVendorsBySubsidiaryListAsync`,
  `GetVendorsByIdsAsync`.
- **NetSuite identity:** `GetNetsuiteIdentityAsync`.

Some list reads use cache decorators. Do not infer that every lookup, detail
read, or dropdown is cached; verify the specific integration method.

### Transaction modules

| Module | NetSuite reads | NetSuite writes |
|---|---|---|
| **Stock Transfer Request** | `GetIntercompanyTransferOrderList`, `GetReturnsList`, `GetTransferOrderList`, `GetStockTransferRequest`, `GetStockTransferRequestLines`, `GetTransferOrderStatuses`. | `CreateStockTransferRequest`, `UpdateStockTransferRequest`, `SubmitStockTransferRequestForApproval`. |
| **Receiving** | `GetPurchaseOrdersListAsync`, `GetPurchaseOrderHeaderAsync`, `GetPurchaseOrderLinesAsync`, `GetTransferOrderListAsync`, `GetTransferOrderHeaderAsync`, `GetTransferOrderLinesAsync`, `GetReturnsListAsync`, `GetReturnsHeaderAsync`, `GetReturnsLinesAsync`, `GetItemReceiptsDatagrid`, `GetItemReceiptHeaderAsync`, `GetItemReceiptLinesAsync`, `GetItemReceiptItemFulfillmentLinesAsync`, `GetSTRItemFulfillments`, `GetItemFulfillmentLines`, `GetBarcodeData`, `GetPurchaseOrderStatuses`, `GetTransferOrderStatuses`. | `PostItemReceipt`. |
| **Supplier Return** | `GetReturnsDataGridAsync`, `GetReturnAsync`, `GetReturnLinesAsync`, `GetReturnCategories`, `GetReturnStatuses`, `GetPurchaseOrdersListAsync`, `GetPurchaseCategoriesAsync`, `GetPurchaseSubcategoriesAsync`, `GetReturnFromPurchaseOrderAsync`, `GetReturnFromPurchaseOrderLinesAsync`, `GetBulkFulfillmentStatusesAsync`, `GetBulkFulfillmentReturnsAsync`; some create/approve operations also query approval eligibility, vendor, item, or source-document data. | `CreateSupplierReturn`, `CreateNewSupplierReturn`, `CreateSupplierReturnFromPurchaseOrder`, `UpdateSupplierReturn`, `SubmitSupplierReturnForApproval`, `ApproveSupplierReturnAsync`, `SubmitBulkFulfillmentAsync`. |
| **Packing** | Three tab grids; selected headers and lines; item-fulfillment labels; trip-ticket exemption checks. | Transfer-order, return, and vendor-return-authorization item fulfillments; printed-marker updates. |
| **Trip Ticket** | `GetTripTicketsAsync`, `GetTripTicketAsync`, `GetParentTripTicketAsync`, `GetParentTripTicketsAsync`, `GetItemfulfillments`, `GetTripTicketFulfillmentsAsync`, `GetTripTicketFulfillmentsBaseParentAsync`. | `SaveTripTicket`, `UpdateTripTicket`, `CancelTripTicket`, plus one Item Fulfillment PATCH per fulfillment when ship status changes. |
| **Inventory Adjustment** | `GetInventoryAdjustmentAsync`, `GetInventoryAdjustmentLinesAsync`, `GetInventoryAdjustmentsAsync`, `GetReceiptsAdjustmentsAsync`, `GetIssuesAdjustmentsAsync`, `GetInventoryAdjustmentReasonsAsync`, `GetInventoryAdjustmentCategoriesAsync`. | `CreateInventoryAdjustment`. |
| **Inventory Transfer Request** | `GetInventoryTransferRequestAsync`, `GetInventoryTransferRequestLinesAsync`, `GetInventoryTransferRequestsDataGridAsync`, `GetStatusTypesAsync`. | `CreateInventoryTransferRequest`, `UpdateInventoryTransferRequest`, `SubmitInventoryTransferRequestForApproval`. |
| **Inventory Counting** | No working read implementation was found in the `Integration.NS` counting integration. | The Web/API command path calls `PatchInventoryCounting` (one PATCH for all countable lines, or no request if none) and `PostInventoryWorksheet` (one RESTlet POST). The separate `InventoryCountingIntegration.PostInventoryCountings` implementation currently throws `NotImplementedException`. |

The service also exposes generic NetSuite operations used by these modules:

- SuiteQL requests (`ExecuteSuiteQLQuery`, and the named SuiteScript query
  helper `NetsuiteQueryWithMetadata`).
- Record REST API GET/POST/PUT/PATCH operations, including transaction
  transformations and custom-record updates.
- RESTlet POST operations for selected receipt, fulfillment, trip-ticket, and
  inventory-worksheet workflows.
- OAuth2 token refresh when the cached access token expires.

### Browser-initiated printouts

Printout URLs are generated by `NetSuitePrint` and fetched directly by the
browser, not through `NetSuiteApiClientService`. Source-defined printout
families include transfer orders, purchase orders, vendor returns, trip
tickets, receiving reports, Packing labels, and inventory-adjustment receipts.
Their exact contribution to the account concurrency limit needs to be
confirmed against NetSuite's governance rules; they are outside the WMS
semaphore regardless.

## Consolidation opportunities to evaluate

These are candidates, not assumed safe changes:

1. **Packing list + aggregate counts:** Packing currently makes separate list
   and aggregate-count SuiteQL requests. Investigate returning both result
   shapes from one SuiteQL query or one server-side bundle, preserving all
   date, subsidiary, status, and fulfillment filters.
2. **Detail header + lines:** opening a Packing row sends two sequential
   queries. A single combined/bundled read may reduce calls, but must preserve
   line paging and header behavior for empty documents.
3. **Print marker:** a print click now makes one idempotent PATCH that sets the
   existing field to `1`; it no longer reads or increments a numeric count.
   Removing that field entirely would require a confirmed alternate NetSuite
   status field and would change the status-filter source.
4. **Read fan-out during forms:** measure supporting dropdown and validation
   reads separately from the transaction write. Cache stable reference data;
   do not cache volatile quantities or approval/transaction state without a
   freshness policy.
5. **Account-wide capacity:** retain the per-process gate but account for all
   app instances and other integrations. The local semaphore cannot coordinate
   capacity used by other processes or browser-initiated print requests.

Before consolidating, capture actual request counts and latency by UI action.
The source inventory gives expected logical calls; production logs and NetSuite
governance monitoring are needed to distinguish cache hits, retries, direct
printout traffic, other clients, and actual concurrent occupancy.

## Main source locations

- `Integration.NS/Services/NetSuiteApiClientService.cs` — HTTP client,
  semaphore, retries, SuiteQL transport, record/RESTlet writes, printed markers.
- `Integration.NS/Helpers/SuiteQLQueryExtensions.cs` — aligned and
  non-aligned paging behavior.
- `Integration.NS/Implementations/Others/Caching/GridResultCache.cs` —
  per-user cache, TTL, and concurrent miss sharing.
- `Integration.NS/Implementations/Transactions/Packing/` — Packing queries.
- `Web.BlazorServer/Components/Pages/Transaction/Packing/` — Packing page,
  grids, detail views, and label selection.
- `Web.BlazorServer/Components/Custom/PrintStatusView.razor` — status-click
  refresh behavior.
- `Web.BlazorServer/Components/Shared/Abstraction/AppPrintLink.razor` and
  `Web.BlazorServer/Components/Shared/Others/NetSuitePrint.cs` — printed-marker
  update and direct browser printout URLs.
