# NetSuite Requests: A Simple Guide

## What is a request?

A request is one time the WMS asks NetSuite to do something. For example:

- **Show me information:** load a list, open a record, or get the print counts.
- **Save a change:** create or update a transaction.
- **Open a printout:** show a label or document in the browser.

One screen action can cause more than one request. The numbers below are normal
cases; caching, retries, and large result lists can change them.

## What happens when I use a screen?

| What you do | What the WMS usually asks NetSuite |
|---|---|
| Open a list screen | Get the rows. If the screen shows print totals, get those too. |
| Open a row | Get the record information and its item lines. Usually two requests. |
| Change pages or filters | Get the rows that match the new selection. |
| Save or submit | Check the latest information if needed, then save the change. |
| Print | Open the printout and update the record's print count. The update currently takes two WMS-to-NetSuite requests: read the old count, then save the new one. |

Just moving to a screen does not always contact NetSuite. It does when that
screen starts loading its list or other information.

## Print totals and status buttons

The **For Printing** and **Printed** totals are shown together, but the WMS does
not always get them together. Some screens use one request for both totals;
older screens use one request for each total.

| Screens | Requests to get both totals | When you click a status |
|---|---:|---|
| Packing: all three tabs | 1 | Reloads the rows only |
| Receiving: Purchase Orders, Transfer Orders, Returns | 1 | Reloads the rows and refreshes the totals: 2 requests |
| Stock Transfer Request, Supplier Return, Trip Ticket | 2 | Reloads the rows and refreshes both totals: up to 3 requests |

The older screens can send their two total requests at the same time. This can
create a brief burst of requests.
On a first screen load, add one more request for the rows: typically 2 total
requests on the combined screens and 3 on the older screens.

## Packing example

Packing has **Stock Transfer Request**, **Returns**, and **Returns to
Supplier** tabs.

- **Open a Packing tab:** normally 2 requests: one for the list and one for the
  print totals.
- **Click For Printing / Printed / All:** normally 1 request to reload the
  rows. Packing does not refresh the totals just because you changed status.
- **Apply a date range or click Sync:** normally 2 requests: rows and totals.
- **Open a row:** normally 2 requests: record information and item lines.
- **Print one label from a row:** normally 4 WMS requests: read and update the
  print count, then refresh the list and totals. The browser also opens the
  NetSuite printout directly.

If you choose a label from a list of multiple labels, the WMS first loads that
list. Printing from that picker normally makes 5 WMS requests: the same
print-count update, then reloads the picker, main list, and totals.

## What kinds of things does the WMS ask NetSuite for?

- **Lists and lookups:** customers, items, locations, vendors, subsidiaries,
  inventory, and transaction lists.
- **Record details:** headers and item lines when you open a transaction.
- **Status totals:** the number of records that are waiting to be printed or
  have already been printed.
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
