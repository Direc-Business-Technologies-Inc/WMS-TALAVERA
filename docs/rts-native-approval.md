# Return to Supplier approval

## Purpose

Document how WMS submits and auto-approves a Return to Supplier (RTS) in
NetSuite. NetSuite's native transaction status is authoritative. The custom
approval field is synchronized for WMS display and filtering, but is not by
itself proof that NetSuite approved the transaction.

## Eligibility

WMS auto-approves an RTS on **Submit for Approval** only when the categories
read from NetSuite satisfy either condition:

```text
(Purchase Category = Trade AND Return Category = Bad Order)
OR
(Purchase Category = Non-trade)
```

Non-trade RTS records are eligible regardless of return category. Missing or
unrecognized category names do not satisfy the rule. Eligibility is evaluated
from a fresh NetSuite read, not from category values supplied by the browser.

For an ineligible RTS, WMS sets `custbody_dbti_submitted_for_approval` to true
using the record REST API and does not call the approval RESTlet. NetSuite
workflows still run in response to that update and may change status fields.
The NetSuite workflow must enforce the same eligibility rule if ineligible RTS
records are required to remain pending; the WMS branch alone cannot guarantee
that outcome.

## Eligible RTS flow

1. WMS performs the existing preferred-vendor and on-hand quantity validation.
2. WMS reads the RTS categories and native transaction status from NetSuite.
3. If eligible, WMS sends a `PUT` request to the NetSuite approval RESTlet:

   ```text
   {GetRestletURI}?script=1848&deploy=1
   ```

   The current request body is:

   ```json
   {
     "type": "vendorreturnauthorization",
     "id": "<RTS internal ID>",
     "values": {
       "orderstatus": "B",
       "custbody_dbti_custom_approval_status": "4",
       "custbody_dbti_submitted_for_approval": true
     },
     "options": {
       "enableSourcing": false,
       "ignoreMandatoryFields": true
     }
   }
   ```

4. WMS requires a JSON response with `success: true` and an `id` matching the
   requested RTS internal ID.
5. WMS re-reads the native status from SuiteQL. It retries reads up to three
   times, one second apart, when the result is still `A`. The RESTlet write is
   never retried automatically.
6. WMS reports success only after the native status is `B`.

## Status values

| Field | Value | Meaning |
|---|---:|---|
| Native Vendor Return Authorization `orderstatus` / SuiteQL `status` | `A` | Pending Approval |
| Native Vendor Return Authorization `orderstatus` / SuiteQL `status` | `B` | Pending Return (the state after native approval) |
| Custom `custbody_dbti_custom_approval_status` | `4` | Approved |

The native `B` mapping was confirmed by the NetSuite administrator's manual
Approve-button test. The custom list value `4` is defined by
`Shared.Libraries.Utilities.NetSuiteApprovalStatus.Approved`.

## Failure and reconciliation

- A RESTlet response that is missing, unsuccessful, or returns a different
  record ID is treated as an unconfirmed write.
- A RESTlet success response followed by native status other than `B` is also
  treated as a failure. The RESTlet may have partially changed the submitted or
  custom approval fields; inspect NetSuite before retrying.
- If the custom status says Approved while the native status remains `A`, do not
  treat the RTS as approved for downstream transactions. Reconcile the record
  and investigate the RESTlet implementation with the NetSuite administrator.
- The RESTlet implementation is owned by the NetSuite administrator. If it
  reports success but `orderstatus` remains `A`, verify its execution and whether
  it must load and save the VRA instead of using `submitFields`.

## Separate Approve RTS action

The WMS **Approve RTS** action remains permission-gated (`OSRN.APPROVE`),
requires the RTS to have been submitted, checks allowed subsidiary access, and
applies the same eligibility rule and RESTlet/native-status verification.

## Sandbox test checklist

Use fresh RTS records; do not use an already-approved transaction to verify a
status transition.

| Purchase category | Return category | Expected WMS behavior |
|---|---|---|
| Trade | Bad Order | Call approval RESTlet; require native status `B` before reporting success |
| Trade | Other category | Submit only; do not auto-approve |
| Non-trade | Any category, including blank | Call approval RESTlet; require native status `B` before reporting success |
| Missing/unknown purchase category | Any | WMS does not call the approval RESTlet; verify NetSuite workflow leaves it pending |

**Workflow alignment:** the configured NetSuite `DBTI - Return to Supplier
Approval` workflow has entry actions that set Transaction Approval Status to
Approved and Order Status to Pending Fulfillment. Confirm its transition rules
apply the same category eligibility before relying on the WMS ineligible branch
to remain pending.

For eligible tests, verify all of the following in NetSuite:

1. The RESTlet execution is successful and its returned ID matches the RTS.
2. SuiteQL reports native `status = 'B'` and `BUILTIN.DF(status)` is Pending Return.
3. `custbody_dbti_custom_approval_status` resolves to Approved (`4`).
4. `custbody_dbti_submitted_for_approval` is true.

If the RESTlet says success but native status remains `A`, record the RESTlet
execution details and System Notes and ask the NetSuite administrator to update
the RESTlet before testing further.

## Implementation references

- `Integration.NS/Implementations/Transactions/SupplierReturnIntegration.cs`
  - `SubmitSupplierReturnForApproval`
  - `ReadApprovalEligibilityAsync`
  - `IsAutoApprovalEligible`
  - `SetNativeAndCustomApprovalAsync`
- `Shared.Libraries/Utilities/NetSuiteApprovalStatus.cs`
- `Integration.NS.Tests/Implementations/Transactions/SupplierReturnPreferredVendorValidationTests.cs`
