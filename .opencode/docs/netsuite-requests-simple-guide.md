# NetSuite Requests: A Simple Guide

## What is a request?

A request is one time the WMS asks NetSuite to do something. For example:

- **Show me information:** load a list, open a record, or look up a detail.
- **Save a change:** create or update a transaction.
- **Open a printout:** show a label or document in the browser.

One screen action can cause more than one request. The numbers below are normal
cases; caching, retries, and large result lists can change them.

## What happens when I use a screen?

| What you do | What the WMS usually asks NetSuite |
|---|---|
| Open a list screen | Get the rows. The numeric print-status totals are no longer loaded. |
| Open a row | Get the record information and its item lines. Usually two requests. |
| Change pages or filters | Get the rows that match the new selection. |
| Save or submit | Check the latest information if needed, then save the change. |
| Print | Open the printout and mark the record as Printed with one WMS-to-NetSuite update. |

Just moving to a screen does not always contact NetSuite. It does when that
screen starts loading its list or other information.

## Print status buttons

The **For Printing**, **Printed**, and **All** buttons remain. They filter the
rows using the existing printed marker, but the numeric totals beside the
buttons have been removed. The WMS no longer sends extra requests to calculate
or refresh those totals.

| Screens | Separate print-status total requests on load | When you click a status |
|---|---:|---|
| Packing, Receiving, Stock Transfer Request, Supplier Return, Trip Ticket | 0 | Reloads the filtered rows |

The grid can still make its normal request(s) to load rows and determine the
grid's overall result count. Those are not print-status totals.

## Packing example

Packing has **Stock Transfer Request**, **Returns**, and **Returns to
Supplier** tabs.

- **Open a Packing tab:** loads the list; no separate print-status total request
  is made.
- **Click For Printing / Printed / All:** normally 1 request to reload the
  filtered rows; no totals are refreshed.
- **Apply a date range or click Sync:** reloads the grid only.
- **Open a row:** normally 2 requests: record information and item lines.
- **Print one label from a row:** normally 2 WMS requests: mark the record as
  Printed, then refresh the list. The browser also opens the
  NetSuite printout directly.

If you choose a label from a list of multiple labels, the WMS first loads that
list. Printing from that picker normally makes 3 WMS requests: the same
printed-status update, then reloads the picker and main list.

## What kinds of things does the WMS ask NetSuite for?

- **Lists and lookups:** customers, items, locations, vendors, subsidiaries,
  inventory, and transaction lists.
- **Record details:** headers and item lines when you open a transaction.
- **Print status:** identifies records as For Printing or Printed and filters
  the grid. Numeric totals beside the status buttons are no longer shown.
- **Saves and updates:** receiving, Packing fulfillments, stock transfers,
  supplier returns, trip tickets, inventory adjustments, and inventory counts.
- **Printouts:** transfer orders, purchase orders, supplier returns, trip
  tickets, receiving reports, Packing labels, and inventory-adjustment
  receipts.

## How the NetSuite limit relates

The limit is about requests happening **at the same time**, not the total
number of users or requests in a day. The WMS currently allows up to **2
requests at once per application server by default**. If the WMS runs on more
than one server, each server has its own allowance. Other systems using the
same NetSuite account also use its capacity.

Printouts open directly from the browser, outside the WMS request queue. Their
effect on the same NetSuite limit should be confirmed with your NetSuite
administrator.

## Keep in mind

These are expected requests based on the code, not a live count from NetSuite.
The WMS can reuse recently loaded list results, retry a failed request, or make
extra requests to load a very large list. For the full module-by-module list,
see the [detailed NetSuite request inventory](./netsuite-request-inventory.md).
