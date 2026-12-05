using Application.DataTransferObjects.Others;
using Application.DataTransferObjects.Others.NS;
using Application.DataTransferObjects.Transactions.InventoryTransferRequest;
using Application.DataTransferObjects.Transactions.Receiving;
using Application.DataTransferObjects.Transactions.Receiving.NS.Payload;
using Application.DataTransferObjects.Transactions.Receiving.SAP;
using Application.UseCases.Repositories.Integration.Others;
using Application.UseCases.Repositories.Integration.Transaction.Receiving;
using Integration.NS.DataTransferObjects.ItemReceipt;
using Integration.NS.DataTransferObjects.Others;
using Integration.NS.DataTransferObjects.Receiving;
using Application.DataTransferObjects.Others.NS;
using Integration.NS.Exceptions;
using Integration.NS.Helpers;
using Integration.NS.Services;
using Integration.SAP.Entities.Transactional.Receiving;
using Mapster;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Entities;
using Shared.Libraries.Utilities;
using Shared.Libraries.ViewModel;
using System.Numerics;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Microsoft.EntityFrameworkCore.DbLoggerCategory;
using static Shared.Libraries.Utilities.DataGridFilterUtilities;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace Integration.NS.Implementations.Transactions;
// this class sucks
public partial class ReceivingIntegration(
    INetSuiteApiClientService netsuiteService,
    IHttpContextAccessor httpContext,
    SuiteQLQueryBuilderFactoryService builderFactory,
    ILogger<ReceivingIntegration> logger)
    : IReceivingIntegration
{
    private const string ReceiptPrintCountsSql = "(SELECT irl.createdfrom AS sourceid, " +
        "MAX(ir.id) AS singlereceiptid, " +
        "SUM(CASE WHEN NVL(ir.custbody_wms_print_count, 0) < 1 THEN 1 ELSE 0 END) AS forprintingcount, " +
        "SUM(CASE WHEN NVL(ir.custbody_wms_print_count, 0) >= 1 THEN 1 ELSE 0 END) AS printedcount " +
        "FROM transaction ir JOIN transactionline irl ON irl.transaction = ir.id AND irl.mainline = 'T' " +
        "WHERE ir.recordtype = 'itemreceipt' GROUP BY irl.createdfrom) ircount";
    /// <summary>
    /// NetSuite CUSTOMLIST_DBTI_PURCHASE_CATEGORY_LIST and
    /// CUSTOMRECORD_DBTI_PURCHASE_CATEGORIES ids (ordinal inserts — reordering
    /// in NetSuite breaks these silently). Rule (colleague-confirmed 2026-10-13):
    /// Trade (category 1) passes untouched; Non-Trade (category 3) is narrowed
    /// to Office Supplies (4), Store Supplies (5), Uniforms (9).
    ///
    /// The rule itself now lives in <see cref="PurchaseCategoryRules"/> and is
    /// shared with the STR Transfer Order / Intercompany grids, which evaluate
    /// the identical rule in memory rather than pushing it down (that OR-group
    /// is a ~45s full scan on their base set). The string projection below is
    /// only here because SuiteQL IN-lists are emitted as quoted literals.
    /// </summary>
    private const int NonTradePurchaseCategoryId = PurchaseCategoryRules.NonTradeCategoryId;
    private static readonly string[] NonTradeSubcategoryIds =
        [.. PurchaseCategoryRules.NonTradeWhitelistedSubcategoryIds.Select(id => id.ToString())];

    /// <summary>
    /// Maps grid property names to the underlying SuiteQL expressions for the
    /// transfer order and returns list queries. These columns are exposed via
    /// SELECT aliases, which NetSuite does not resolve in WHERE/ORDER BY.
    /// Includes both the NS DTO alias names and the web VM property names
    /// (From/ToSubsidiary, Source/DestinationWarehouse) that grids send after
    /// handler projection.
    /// </summary>
    private static Dictionary<string, string> TransferOrderColumnMap { get; } = new()
    {
        ["SourceSubsidiary"] = "BUILTIN.DF(t.subsidiary)",
        ["FromSubsidiary"] = "BUILTIN.DF(t.subsidiary)",
        ["DestinationSubsidiary"] = "BUILTIN.DF(t.tosubsidiary)",
        ["ToSubsidiary"] = "BUILTIN.DF(t.tosubsidiary)",
        ["Location"] = "BUILTIN.DF(tl.location)",
        ["SourceWarehouse"] = "BUILTIN.DF(ml.location)",
        ["TransferLocation"] = "BUILTIN.DF(t.transferlocation)",
        ["DestinationWarehouse"] = "BUILTIN.DF(t.transferlocation)",
        ["VendorName"] = "BUILTIN.DF(t.custbody_dbti_return_to_vendor)",
        ["Vendor"] = "BUILTIN.DF(t.custbody_dbti_return_to_vendor)",
        ["Date"] = "t.trandate",
        ["DateLastModified"] = "t.lastmodifieddate",
        ["ReferenceNumber"] = "t.tranid",
        ["Status"] = "s.name",
        ["Remarks"] = "t.memo",
    };

    /// <summary>
    /// Maps grid property names to the underlying SuiteQL expressions for the
    /// purchase order list query. Computed and BUILTIN.DF columns are aliased
    /// in the SELECT and must be expanded for WHERE/ORDER BY.
    /// </summary>
    private static Dictionary<string, string> PurchaseOrderColumnMap { get; } = new()
    {
        ["Date"] = "t.trandate",
        ["DateLastModified"] = "t.lastmodifieddate",
        ["DeliveryDate"] = "t.custbody_dbti_order_date",
        ["VendorName"] = "BUILTIN.DF(t.entity)",
        ["PurchaseCategory"] = "BUILTIN.DF(t.custbody_dbti_purchase_category)",
        ["PurchaseSubcategory"] = "BUILTIN.DF(t.custbody_dbti_purchase_subcategory)",
        ["Status"] = "s.name",
        ["Remarks"] = "t.memo",
        ["Location"] = "t.location",
        ["TransferLocation"] = "t.transferlocation",
        ["ReferenceNumber"] = "t.tranid",
    };

    public Task<PurchaseDeliveryNoteHeaderSAPDTO?> GetPurchaseDeliveryNoteHeaderAsync(int docEntry)
    {
        throw new NotImplementedException();
    }

    public Task<IEnumerable<PurchaseDeliveryNoteLineSAPDTO>> GetPurchaseDeliveryNoteLinesAsync(int docEntry)
    {
        throw new NotImplementedException();
    }

    public Task<(IEnumerable<PurchaseDeliveryNoteSAPDTO>, int)> GetPurchaseDeliveryNotesListAsync(DataGridIntent intent)
    {
        throw new NotImplementedException();
    }

    public async Task<PurchaseOrderDTO?> GetPurchaseOrderHeaderAsync(string docEntry)
    {
        var query = builderFactory.Create()
            .Select(
                ("t.id", nameof(PurchaseOrderDTO.Id)),
                ("t.tranid", nameof(PurchaseOrderDTO.ReferenceNumber)),
                ("TO_CHAR(t.custbody_dbti_order_date, 'YYYY-MM-DD\"T\"HH24:MI:SS') ", nameof(PurchaseOrderDTO.Date)),
                ("TO_CHAR(t.custbody_dbti_est_receipt_date, 'YYYY-MM-DD\"T\"HH24:MI:SS') ", nameof(PurchaseOrderDTO.DeliveryDate)),
                ("BUILTIN.DF(t.entity)", nameof(PurchaseOrderDTO.VendorName)),
                ("t.memo", nameof(PurchaseOrderDTO.Memo))
            )
            .From("transaction t")
            .WithFilters(
                Equal("t.tranid", docEntry)
            )
            .Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<PurchaseOrderDTO>(query.Query);
        return response.items.FirstOrDefault();
    }

    public async Task<IEnumerable<Application.DataTransferObjects.Transactions.Receiving.PurchaseOrderLineDTO>> GetPurchaseOrderLinesAsync(string docEntry)
    {
        var query = builderFactory.Create()
            .Select(
                ("tl.id", nameof(PurchaseOrderLineDTO.LineNumber)),
                ("BUILTIN.DF(tl.units)", nameof(PurchaseOrderLineDTO.UoM)),
                ("BUILTIN.DF(tl.location)", nameof(PurchaseOrderLineDTO.Location)),
                ("item.displayname", nameof(PurchaseOrderLineDTO.ItemDescription)),
                ("item.itemid", nameof(PurchaseOrderLineDTO.ItemCode)),
                ("(tl.quantity / NVL(uom.conversionrate, 1))", nameof(PurchaseOrderLineDTO.QuantityPlanned))
            )
            .From("transaction t")
            .Join("transactionline tl", on: "tl.transaction = t.id")
            .Join("item", on: "item.id = tl.item")
            .LeftJoin("unitstypeuom uom", on: "uom.internalid = tl.units")
            .WithFilters(
                Equal("t.tranid", docEntry),
                Equal("tl.mainline", "F")
            ).Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<Application.DataTransferObjects.Transactions.Receiving.PurchaseOrderLineDTO>(query.Query);

        return response.items;
    }

    private string AllowedPurchaseOrderLinesSql(int[] allowedLocations)
    {
        // Eligibility is "any line in an allowed location", not mainline location.
        // Reduce to one source ID before joining headers/receipts to avoid fan-out.
        var query = builderFactory.Create()
            .Distinct()
            .Select(("pol.transaction", "sourceid"))
            .From("transactionline pol")
            .Join("transaction po", "po.id = pol.transaction")
            .WithFilters(Equal("po.recordtype", "purchaseorder"), In("pol.location", allowedLocations))
            .Build();
        return $"({query.Query}) allowedpo";
    }

    public async Task<(IEnumerable<PurchaseOrderDataGridDTO>, int)> GetPurchaseOrdersListAsync(DataGridIntent intent)
    {
        intent = intent.Snapshot();
        var receivedDates = ExtractReturnsReceivedDates(intent);
        var includeCompletedReceived = intent.Filters.RemoveAll(filter => filter.Property == "IncludeCompletedReceived") > 0;
        if (intent.Sorts.Count == 0) intent.Sorts.Add(DataGridSortUtilities.Descending("ReferenceNumber"));

        int[] AllowedLocations = [-1];
        string? claimValue = httpContext.HttpContext?.User?.FindFirst("com.direcbusiness.wms.nsAllowedLocations")?.Value;
        if (claimValue is not null)
        {
            AllowedLocations = JsonSerializer.Deserialize<int[]>(claimValue) ?? [-1];
        }

        var builder = builderFactory.Create()
            .Distinct()
            .Select(
                ("t.id", "Id"),
                ("t.tranid", "ReferenceNumber"),
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", "Date"),
                ("TO_CHAR(t.lastmodifieddate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", "DateLastModified"),
                ("t.location", "Location"),
                ("TO_CHAR(t.custbody_dbti_order_date, 'YYYY-MM-DD\"T\"HH24:MI:SS')", "DeliveryDate"),
                ("t.memo", "Memo"),
                ("t.location", "LocationId"),
                ("BUILTIN.DF(t.entity)", "VendorName"),
                ("BUILTIN.DF(t.custbody_dbti_purchase_category)", "PurchaseCategory"),
                ("BUILTIN.DF(t.custbody_dbti_purchase_subcategory)", "PurchaseSubcategory"),
                ("s.name", nameof(PurchaseOrderDataGridDTO.Status)),
                ("t.transferlocation", "TransferLocation"),
                ("NVL(ircount.forprintingcount, 0)", nameof(PurchaseOrderDataGridDTO.ForPrintingIRCount)),
                ("NVL(ircount.printedcount, 0)", nameof(PurchaseOrderDataGridDTO.PrintedIRCount)),
                ("NVL(ircount.singlereceiptid, 0)", nameof(PurchaseOrderDataGridDTO.SingleReceiptId)))
            .From("transaction t")
            .Join(AllowedPurchaseOrderLinesSql(AllowedLocations), "allowedpo.sourceid = t.id")
            .LeftJoin(ReceiptPrintCountsSql, "ircount.sourceid = t.id")
            .LeftJoin("purchaseorderstatus s", on: "s.id = t.status")
            .WithDatagridIntent(intent, PurchaseOrderColumnMap.Concat(new Dictionary<string, string>
            {
                [nameof(PurchaseOrderDataGridDTO.ForPrintingIRCount)] = "NVL(ircount.forprintingcount, 0)",
                [nameof(PurchaseOrderDataGridDTO.PrintedIRCount)] = "NVL(ircount.printedcount, 0)",
                [nameof(PurchaseOrderDataGridDTO.SingleReceiptId)] = "NVL(ircount.singlereceiptid, 0)"
            }).ToDictionary())
            .WithFilters(
                Equal("t.recordtype", "purchaseorder"),
                In("t.status", includeCompletedReceived ? new string[] { "B", "D", "E", "F", "G" } : new string[] { "B", "D", "E" }),
                Any(
                    IsNull("t.custbody_dbti_custom_approval_status"),
                    NotEqual("t.custbody_dbti_custom_approval_status", "20")),
                Any(
                    NotEqual("t.custbody_dbti_purchase_category", NonTradePurchaseCategoryId),
                    In("t.custbody_dbti_purchase_subcategory", NonTradeSubcategoryIds))
            )
            .WithSubsidiaries(httpContext, "t");

        ApplyReturnsReceivedDates(builder, receivedDates, "t.id");
        SuiteQLQuery query = builder.Build();

        return await QueryListWithOffsetClampAsync(intent, "Purchase orders list", async skipOverride =>
        {
            if (skipOverride.HasValue) query.Offset = skipOverride.Value;

            var response = await query.ExecuteWithPaging<PurchaseOrderDataGridDTO>(netsuiteService, intent.CancellationToken);
            return response;
        });
    }

    public async Task<(IEnumerable<TransferOrderDataGridDTO>, int count)> GetTransferOrderListAsync(DataGridIntent intent)
    {
        intent = intent.Snapshot();
        var receivedDates = ExtractReturnsReceivedDates(intent);
        var includeCompletedReceived = intent.Filters.RemoveAll(filter => filter.Property == "IncludeCompletedReceived") > 0;

        if (intent.Sorts.Count == 0) intent.Sorts.Add(DataGridSortUtilities.Descending("ReferenceNumber"));

        List<int> allowedSubsidiaries = [];
        string? claimValue = httpContext.HttpContext?.User?.FindFirst("com.direcbusiness.wms.nsAllowedSubsidiaries")?.Value;
        if (claimValue is not null)
        {
            allowedSubsidiaries = JsonSerializer.Deserialize<List<int>>(claimValue) ?? [];
        }

        int[] AllowedLocations = [-1];
        claimValue = httpContext.HttpContext?.User?.FindFirst("com.direcbusiness.wms.nsAllowedLocations")?.Value;
        if (claimValue is not null)
        {
            AllowedLocations = JsonSerializer.Deserialize<int[]>(claimValue) ?? [-1];
        }


        var query = builderFactory.Create()
            .Select(
                ("t.id", "Id"),
                ("t.tranid", "ReferenceNumber"),
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", "Date"),
                ("TO_CHAR(t.lastmodifieddate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", "DateLastModified"),
                ("BUILTIN.DF(t.subsidiary)", "SourceSubsidiary"),
                ("BUILTIN.DF(t.tosubsidiary)", "DestinationSubsidiary"),
                ("BUILTIN.DF(tl.location)", "Location"),
                ("s.name", nameof(TransferOrderDataGridDTO.Status)),
                ("t.memo", nameof(TransferOrderDataGridDTO.Remarks)),
                ("BUILTIN.DF(t.transferlocation)", "TransferLocation"),
                ("NVL(ircount.forprintingcount, 0)", nameof(TransferOrderDataGridDTO.ForPrintingIRCount)),
                ("NVL(ircount.printedcount, 0)", nameof(TransferOrderDataGridDTO.PrintedIRCount)),
                ("NVL(ircount.singlereceiptid, 0)", nameof(TransferOrderDataGridDTO.SingleReceiptId))
                )
            .From("transaction t")
            .Join("transactionline tl", on: "tl.transaction = t.id")
            .LeftJoin(ReceiptPrintCountsSql, "ircount.sourceid = t.id")
            .LeftJoin("transferorderstatus s", on: "t.status = s.id")
            .WithFilters(
                Equal("tl.mainline", "T"),
                NotEqual("t.custbody_dbti_transfer_category", 4), // returns - bad items
                NotEqual("t.custbody_dbti_transfer_category", 3), // returns - good items
                In("t.status", includeCompletedReceived ? new string[] { "F", "E", "G" } : new string[] { "F", "E" }),
                Any(
                    All(
                        Equal("t.recordtype", "intercompanytransferorder"),
                        In("t.tosubsidiary", allowedSubsidiaries)
                    ),
                    All(
                        Equal("t.recordtype", "transferorder"),
                        In("t.subsidiary", allowedSubsidiaries)
                    )
                ),
                In("t.transferlocation", AllowedLocations)
            )
            .WithDatagridIntent(intent, TransferOrderColumnMap.Concat(new Dictionary<string, string>
            {
                [nameof(TransferOrderDataGridDTO.ForPrintingIRCount)] = "NVL(ircount.forprintingcount, 0)",
                [nameof(TransferOrderDataGridDTO.PrintedIRCount)] = "NVL(ircount.printedcount, 0)"
            }).ToDictionary());

        ApplyReturnsReceivedDates(query, receivedDates, "t.id");
        var builtQuery = query.Build();

        return await QueryListWithOffsetClampAsync(intent, "Transfer orders list", async skipOverride =>
        {
            if (skipOverride.HasValue) builtQuery.Offset = skipOverride.Value;

            var response = await builtQuery.ExecuteWithPaging<TransferOrderDataGridDTO>(netsuiteService, intent.CancellationToken);
            return response;
        });
    }

    /// <summary>
    /// Runs a paged list query with a single offset-clamp retry. NetSuite
    /// rejects any offset past the end of its (possibly empty) result set, and
    /// persisted Radzen pager positions routinely request such offsets once a
    /// result set shrinks or empties. Falls back to the last legal page using
    /// NetSuite's "between 0 and N" hint, else the first page. A second
    /// OffsetOutOfBounds means the data moved under us; surface it rather than
    /// looping.
    /// </summary>
    private async Task<(IEnumerable<T> items, int totalResults)> QueryListWithOffsetClampAsync<T>(
        DataGridIntent intent,
        string gridName,
        Func<int?, Task<Application.DataTransferObjects.Others.NS.NetSuiteResponse<T>>> executeQuery)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var response = await executeQuery(null);
            return (response.items, response.totalResults);
        }
        catch (NetSuiteValidationException ex) when (ex.ErrorCode == NetSuiteErrorCode.OffsetOutOfBounds)
        {
            var take = intent.Take <= 0 ? 10 : intent.Take;
            var bound = NetSuiteErrorCodes.GetOffsetUpperBound(ex.Message, ex.Detail);
            var retrySkip = bound.HasValue
                ? Math.Max(0, (bound.Value / take) * take)
                : 0;

            if (retrySkip == intent.Skip)
            {
                throw;
            }

            logger.LogWarning(
                ex,
                "{GridName} requested offset {Skip} is out of bounds; retrying once at offset {RetrySkip}.",
                gridName, intent.Skip, retrySkip);

            var retry = await executeQuery(retrySkip);
            return (retry.items, retry.totalResults);
        }
        finally
        {
            logger.LogInformation("Receiving {GridName} completed in {ElapsedMs} ms; take: {Take}; skip: {Skip}",
                gridName, Stopwatch.GetElapsedTime(started).TotalMilliseconds, intent.Take, intent.Skip);
        }
    }

    public Task<IEnumerable<PurchaseTypeSAPDTO>> GetPurchaseTypesAsync()
    {
        throw new NotImplementedException();
    }

    public Task<bool> PostGoodsReceiptPOAsync(PurchaseDeliveryNoteDTO data)
    {
        throw new NotImplementedException();
    }

    public async Task<TransferOrderDTO?> GetTransferOrderHeaderAsync(string docEntry)
    {
        var query = builderFactory.Create()
            .Select(
                ("t.id", "Id"),
                ("t.tranid", "ReferenceNumber"),
                ("t.status", "Status"),
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", "Date"),
                ("BUILTIN.DF(t.subsidiary)", "FromSubsidiary"),
                ("BUILTIN.DF(t.tosubsidiary)", "ToSubsidiary"),
                ("BUILTIN.DF(tl.location)", "Location"),
                ("BUILTIN.DF(t.transferlocation)", "TransferLocation"),
                ("CONCAT(e.firstname,CONCAT(' ',e.lastname))", "PreparedBy")
            )
            .From("transaction t")
            .Join("transactionline tl", on: "tl.transaction = t.id")
            .LeftJoin("employee e", on: "e.id = t.custbody_dbti_prepared_by")
            .WithFilters(
                In("t.recordtype", new string[] { "transferorder", "intercompanytransferorder" }),
                Equal("tl.mainline", "T"),
                Equal("t.tranid", docEntry),
                NotEqual("t.custbody_dbti_transfer_category", 3),
                NotEqual("t.custbody_dbti_transfer_category", 4),
                In("t.status", new string[] { "F", "E" })
            ).Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<TransferOrderDTO>(query.Query);
        return response.items.FirstOrDefault();
    }

    public async Task<(IEnumerable<Application.DataTransferObjects.Transactions.Receiving.NS.ReceivingLineNSDTO>, int)> GetTransferOrderLinesAsync(string Id, DataGridIntent intent)
    {
        try
        {
            var response = await QueryTransferOrderLinesAsync(Id, intent);
            return (response.items, response.totalResults);
        }
        catch (NetSuiteValidationException ex) when (ex.ErrorCode == NetSuiteErrorCode.OffsetOutOfBounds)
        {
            // Radzen derives Skip from CurrentPage * PageSize, so the requested
            // offset can land past the end of the result set: changing the page
            // size on a later page, a stale persisted page index, or a
            // filter/sort that shrank the result set. Clamp to the last legal
            // page and retry once so the user sees rows instead of a 404.
            //
            // Preference order: the N from NetSuite's "between 0 and N" hint
            // (last legal start = largest multiple of Take within N), else the
            // first page. Single retry only — a second OffsetOutOfBounds means
            // the data moved under us; surface it rather than looping.
            var take = intent.Take <= 0 ? 10 : intent.Take;
            var bound = NetSuiteErrorCodes.GetOffsetUpperBound(ex.Message, ex.Detail);
            var retrySkip = bound.HasValue
                ? Math.Max(0, (bound.Value / take) * take)
                : 0;

            if (retrySkip == intent.Skip)
            {
                throw;
            }

            logger.LogWarning(
                ex,
                "Transfer order {TransferOrderId} lines requested offset {Skip} is out of bounds; retrying once at offset {RetrySkip}.",
                Id, intent.Skip, retrySkip);

            var retry = await QueryTransferOrderLinesAsync(Id, intent, skipOverride: retrySkip);
            throw new NetSuiteOffsetCorrectedException<IEnumerable<Application.DataTransferObjects.Transactions.Receiving.NS.ReceivingLineNSDTO>>(retry.items, retry.totalResults, retrySkip, ex);
        }
    }

    /// <summary>
    /// Builds the TO-lines SuiteQL query from <paramref name="intent"/> and runs
    /// it. The query text is rebuilt per attempt (rather than mutating
    /// <paramref name="intent"/>) so the caller's grid state is never rewritten
    /// behind Radzen's back.
    /// </summary>
    private async Task<Application.DataTransferObjects.Others.NS.NetSuiteResponse<Application.DataTransferObjects.Transactions.Receiving.NS.ReceivingLineNSDTO>> QueryTransferOrderLinesAsync(string Id, DataGridIntent intent, int? skipOverride = null)
    {
        var query = builderFactory.Create()
            .Select(
                ("item.itemId", "ItemCode"),
                ("BUILTIN.DF(tl.units)", "UoM"),
                ("BUILTIN.DF(tl.location)", "DestinationLocation"),
                ("item.displayname", "ItemDescription"),
                ("(tl.quantity / NVL(uom.conversionrate, 1))", "QuantityPlanned"),
                ("(tl.quantityshiprecv / NVL(uom.conversionrate, 1))", "QuantityReceived"),
                ("((tl.quantity - tl.quantityshiprecv) / NVL(uom.conversionrate, 1))", "QuantityOpen"))
            .From("transactionline tl")
            .Join("item item", on: "item.id = tl.item")
            .Join("transaction t", on: "t.id = tl.transaction")
            .LeftJoin("unitstypeuom uom", on: "uom.internalid = tl.units")
            .WithFilters(
                NotEqual("t.custbody_dbti_transfer_category", 3),
                NotEqual("t.custbody_dbti_transfer_category", 4),
                Equal("t.tranid", Id),
                Equal("tl.transactionlinetype", "RECEIVING")
            )
            .WithDatagridIntent(intent)
            .Build();

        if (skipOverride.HasValue)
        {
            query.Offset = skipOverride.Value;
        }

        return await netsuiteService.ExecuteSuiteQLQuery<Application.DataTransferObjects.Transactions.Receiving.NS.ReceivingLineNSDTO>(query.Query, limit: query.Limit, offset: query.Offset);
    }

    public async Task<(IEnumerable<ReturnsDataGridDTO>, int count)> GetReturnsListAsync(DataGridIntent intent)
    {
        return await QueryListWithOffsetClampAsync(intent, "Returns list", async skipOverride =>
        {
            var response = await QueryReturnsListAsync(intent, skipOverride);
            return response;
        });
    }

    private async Task<Application.DataTransferObjects.Others.NS.NetSuiteResponse<ReturnsDataGridDTO>> QueryReturnsListAsync(DataGridIntent intent, int? skipOverride = null)
    {
        intent = intent.Snapshot();
        var receivedDates = ExtractReturnsReceivedDates(intent);
        var includeCompletedReceived = intent.Filters.RemoveAll(filter => filter.Property == "IncludeCompletedReceived") > 0;

        if (intent.Sorts.Count == 0) intent.Sorts.Add(DataGridSortUtilities.Descending("ReferenceNumber"));

        int[] AllowedLocations = [-1];
        string? claimValue = httpContext.HttpContext?.User?.FindFirst("com.direcbusiness.wms.nsAllowedLocations")?.Value;
        if (claimValue is not null)
        {
            AllowedLocations = JsonSerializer.Deserialize<int[]>(claimValue) ?? [-1];
        }

        List<AppFilterDescriptor> filters =
        [
            In("t.recordtype", new string[] { "intercompanytransferorder", "transferorder" }),
            In("t.status", includeCompletedReceived ? new string[] { "D", "F", "E", "G" } : new string[] { "D", "F", "E" }),
            Any(
                Equal("t.custbody_dbti_transfer_category", 3),
                Equal("t.custbody_dbti_transfer_category", 4)),
            In("t.transferlocation", AllowedLocations)
        ];

        var subsidiaryScope = ReturnSubsidiaryScope();
        if (subsidiaryScope is not null) filters.Add(subsidiaryScope);

        var query = builderFactory.Create()
            .Select(
                ("t.id", "Id"),
                ("t.tranid", "ReferenceNumber"),
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", "Date"),
                ("TO_CHAR(t.lastmodifieddate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", "DateLastModified"),
                ("BUILTIN.DF(t.subsidiary)", "SourceSubsidiary"),
                ("BUILTIN.DF(t.tosubsidiary)", "DestinationSubsidiary"),
                ("BUILTIN.DF(t.custbody_dbti_return_to_vendor)", "VendorName"),
                ("BUILTIN.DF(ml.location)", "Location"),
            ("s.name", nameof(ReturnsDataGridDTO.Status)),
            ("BUILTIN.DF(t.transferlocation)", "TransferLocation"),
            ("t.memo", "Memo"),
            ("NVL(ircount.forprintingcount, 0)", nameof(ReturnsDataGridDTO.ForPrintingIRCount)),
            ("NVL(ircount.printedcount, 0)", nameof(ReturnsDataGridDTO.PrintedIRCount)),
            ("NVL(ircount.singlereceiptid, 0)", nameof(ReturnsDataGridDTO.SingleReceiptId))
        )
        .From("transaction t")
        .LeftJoin(ReceiptPrintCountsSql, "ircount.sourceid = t.id")
            .LeftJoin("transferorderstatus s", on: "s.id = t.status")
            .LeftJoin("transactionline ml", "ml.transaction = t.id AND ml.mainline = 'T'")
            .WithDatagridIntent(intent, TransferOrderColumnMap.Concat(new Dictionary<string, string>
            {
                [nameof(ReturnsDataGridDTO.ForPrintingIRCount)] = "NVL(ircount.forprintingcount, 0)",
                [nameof(ReturnsDataGridDTO.PrintedIRCount)] = "NVL(ircount.printedcount, 0)",
                [nameof(ReturnsDataGridDTO.SingleReceiptId)] = "NVL(ircount.singlereceiptid, 0)"
            }).ToDictionary())
            .WithFilters([.. filters]);

        ApplyReturnsReceivedDates(query, receivedDates, "t.id");
        var builtQuery = query.Build();
        if (skipOverride.HasValue)
        {
            builtQuery.Offset = skipOverride.Value;
        }

        var response = await builtQuery.ExecuteWithPaging<ReturnsDataGridDTO>(netsuiteService, intent.CancellationToken);
        return response;
    }

    public async Task<ReturnsDTO?> GetReturnsHeaderAsync(string docEntry)
    {
        List<AppFilterDescriptor> filters =
        [
            In("t.recordtype", new string[] { "intercompanytransferorder", "transferorder" }),
            Any(
                Equal("t.custbody_dbti_transfer_category", 3),
                Equal("t.custbody_dbti_transfer_category", 4)),
            Equal("t.tranid", docEntry)
        ];

        var subsidiaryScope = ReturnSubsidiaryScope();
        if (subsidiaryScope is not null) filters.Add(subsidiaryScope);

        var query = builderFactory.Create()
            .Select(
                ("t.id", nameof(ReturnsDTO.Id)),
                ("t.tranid", "ReferenceNumber"),
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", "Date"),
                ("BUILTIN.DF(t.subsidiary)", "FromSubsidiary"),
                ("BUILTIN.DF(t.custbody_dbti_return_to_vendor)", "Vendor"),
                ("BUILTIN.DF(tl.location)", "FromWarehouse"),
                ("BUILTIN.DF(t.transferlocation)", "ToWarehouse"),
                ("CONCAT(e.firstname,CONCAT(' ',e.lastname))", "PreparedBy")
            )
            .From("transaction t")
            .Join("transactionline tl", "tl.transaction = t.id AND tl.mainline = 'T'")
            .LeftJoin("employee e", "e.id = t.custbody_dbti_prepared_by")
            .WithFilters([.. filters]).Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<ReturnsDTO>(query.Query);
        return response.items.FirstOrDefault();
    }

    public async Task<IEnumerable<ReturnsLineDTO>> GetReturnsLinesAsync(string docEntry)
    {
        var query = builderFactory.Create()
            .Select(
                ("item.itemid", "ItemCode"),
                ("BUILTIN.DF(tl.units)", "UoM"),
                ("BUILTIN.DF(tl.location)", "Location"),
                ("item.displayname", "ItemDescription"),
                ("(tl.quantity / NVL(uom.conversionrate, 1))", "QuantityPlanned")
            )
            .From("transactionline tl")
            .Join("transaction t", on: "tl.transaction = t.id")
            .Join("item", on: "tl.item = item.id")
            .LeftJoin("unitstypeuom uom", on: "tl.units = uom.internalid")
            .WithFilters(
                In("t.recordtype", new string[] { "intercompanytransferorder", "transferorder" }),
                Equal("tl.transactionlinetype", "RECEIVING"),
                Equal("t.tranid", docEntry),
                Equal("tl.mainline", "F")
            ).Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<ReturnsLineDTO>(query.Query);
        return [.. response.items];
    }

    private AppFilterDescriptor? ReturnSubsidiaryScope()
    {
        string? claimValue = httpContext.HttpContext?.User?.FindFirst("com.direcbusiness.wms.nsAllowedSubsidiaries")?.Value;
        if (claimValue is null) return null;

        List<int> allowedSubsidiaries = JsonSerializer.Deserialize<List<int>>(claimValue) ?? [];
        if (allowedSubsidiaries.Count == 0) return null;

        return Any(
            All(
                Equal("t.recordtype", "intercompanytransferorder"),
                In("t.tosubsidiary", allowedSubsidiaries)
            ),
            All(
                Equal("t.recordtype", "transferorder"),
                In("t.subsidiary", allowedSubsidiaries)
            )
        );
    }

    public async Task<ItemReceiptDTO?> GetItemReceiptHeaderAsync(string docEntry)
    {
        var query = builderFactory.Create()
            .Select(
                ("t.id", "SourceInternalId"),
                ("t.tranid", "CreatedFrom"),
                ("s.custrecord_dbti_default_bo_location", "DefaultBO"),
                ("t.custbody_dbti_receiving_category", "ReceivingCategory"),
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", "Date"),
                ("t.location", nameof(ItemReceiptNSDTO.LocationId)),
                ("BUILTIN.DF(t.location)", nameof(ItemReceiptNSDTO.LocationName)),
                ("s.name", "Subsidiary"),
                ("BUILTIN.DF(t.tosubsidiary)", "ToSubsidiary"),
                ("vba.custrecord_dbti_vba_assigned_bin", "VendorPrefferedBin"),
                ("CASE WHEN t.custbody_dbti_transfer_category IN (3,4) THEN BUILTIN.DF(t.custbody_dbti_return_to_vendor) ELSE BUILTIN.DF(t.entity) END", "Vendor"),
                ("BUILTIN.DF(t.location)", "Location"),
                ("BUILTIN.DF(t.transferlocation)", "TransferLocation"),
                ("CASE WHEN t.custbody_dbti_transfer_category IN (3,4) THEN \'Returns\' ELSE t.type END", "Type"),
                ("t.custbody_dbti_prepared_by", "PreparedBy")
            )
            .From("transaction t")
            .LeftJoin("customrecord_dbti_vendor_bin_assignment vba", on: "t.entity = vba.custrecord_dbti_vba_vendor")
            .Join("subsidiary s", on: "t.subsidiary = s.id")
            .WithFilters(
                In("t.type", new string[] { "TrnfrOrd", "PurchOrd" }),
                Equal("t.tranid", docEntry)
            ).Build();



        var response = await netsuiteService.ExecuteSuiteQLQuery<ItemReceiptNSDTO>(query.Query);

        var result = response.items.FirstOrDefault();
        if (result is null) return null;



        return result.Adapt(new ItemReceiptDTO()
        {
            Location = new()
            {
                Id = result.LocationId,
                Name = result.LocationName
            }
        });
    }

    public async Task<IEnumerable<ItemReceiptLineDTO>> GetItemReceiptItemFulfillmentLinesAsync(string docEntry)
    {
        var query = builderFactory.Create().Select(("t.id", "Id"))
            .From("transaction t").WithFilters(Equal("t.tranid", docEntry),
                Equal("t.recordtype", "itemfulfillment")).Build();
        var matches = await ReadCompleteAsync<OperationalDocumentIdentity>(query.Query);
        if (matches.Count != 1 || matches[0].Id <= 0)
            throw new InvalidOperationException("Could not uniquely identify the Item Fulfillment. Reload and retry.");
        return await ReadOperationalFulfillmentAsync(matches[0].Id);
    }


    public async Task<IEnumerable<ItemReceiptLineDTO>> GetItemReceiptLinesAsync(string docEntry, bool transferorder = false)
        => await GetItemReceiptLinesAsync(docEntry, transferorder, null);

    private async Task<IEnumerable<ItemReceiptLineDTO>> GetItemReceiptLinesAsync(
        string docEntry, bool transferorder, IReadOnlyCollection<int>? receivingLineIds)
    {

        var builder = builderFactory.Create()
            .Select(
                ("item.itemid", "ItemCode"),
                ("item.id", "ItemId"),
                ("item.usebins", nameof(ItemReceiptLineDTO.ItemUseBins)),
                ("tl.id", "LineNumber"),
                ("uom.unitname", "UoM"),
                ("uom.conversionrate", "UoMRate"),
                ("loc.name", nameof(ItemReceiptLineDTO.LocationName)),
                ("loc.id", nameof(ItemReceiptLineDTO.LocationId)),
                ("loc.usebins", "LocationUsesBins"),
                ("item.displayname", "ItemDescription"),
                ("barcode.name", nameof(ItemReceiptLineDTO.ItemBarcode)),
                ("pb.bin", "PrefferedBinAssignmentId"),
                ("item.weight", nameof(ItemReceiptLineDTO.WeightPerItem)),
                ("tl.custcol_dbti_actual_weight", nameof(ItemReceiptLineDTO.WeightActual)),
                ("ABS(tl.quantity / uom.conversionrate)", "QuantityPlanned"),
                ("(tl.quantityshiprecv / uom.conversionrate)", "QuantityReceived")
            )
            .From("transactionline tl")
            .Join("item", on: "tl.item = item.id")
            .Join("transaction t", on: "tl.transaction = t.id")
            .Join("location loc", on: "tl.location = loc.id")
            .Join("unitstypeuom uom", on: "tl.units = uom.internalid")
            // These lookup tables are not guaranteed to be unique on the join keys.
            // Collapse them before joining so one source transaction line remains one
            // receipt row. If multiple distinct preferred bins are marked for an
            // item/location, leave the assignment unset rather than choosing a bin
            // arbitrarily; the user can select the correct bin in inventory detail.
            .LeftJoin("(SELECT CASE WHEN COUNT(DISTINCT ibq.bin) = 1 THEN MIN(ibq.bin) ELSE NULL END AS bin, ibq.item, b.location FROM itembinquantity ibq JOIN bin b ON ibq.bin = b.id WHERE ibq.preferredbin = \'T\' GROUP BY ibq.item, b.location) pb", on: "pb.item = item.id AND pb.location = tl.location")
            // A barcode-per-UoM key may have multiple records. The grid has a
            // single display column, so use a stable representative value while
            // retaining the source line exactly once. Barcode resolution itself
            // still uses the barcode lookup path, not this display value.
            .LeftJoin("(SELECT MIN(b.name) AS name, b.custrecord_bpu_item, b.custrecord_bpu_uom FROM CUSTOMRECORD_BARCODE_PER_UOM b GROUP BY b.custrecord_bpu_item, b.custrecord_bpu_uom) barcode", "barcode.custrecord_bpu_uom = tl.units AND barcode.custrecord_bpu_item = tl.item")
            .WithFilters(
                Equal("t.tranid", docEntry),
                Equal("tl.mainline", "F")
            );

        if (transferorder)
        {
            builder = builder.WithFilters(Equal("tl.transactionlinetype", "RECEIVING"));
        }

        // IF verification only needs its mapped TO lines. Reading the entire TO
        // here exceeds NetSuite's 1,000-row page for large transfer orders.
        if (receivingLineIds is not null)
        {
            if (receivingLineIds.Count == 0) throw OperationalReadError("fulfillment has no mapped receiving lines");
            builder = builder.WithFilters(In("tl.id", receivingLineIds));
        }

        var query = builder.Build();

        return await ReadCompleteAsync<ItemReceiptLineDTO>(query.Query);
    }

    /// <summary>
    /// Per-receiving-line planned vs received quantities of the source Transfer Order,
    /// read from the TO ledger (<c>quantityshiprecv</c>) rather than from Item Receipts
    /// linked to an Item Fulfillment. Receipts posted from mobile are linked TO→IR, so an
    /// IF-based sum cannot see them; the TO counter can. Keyed by TO line id, which is what
    /// <c>ItemReceiptLineDTO.LineNumber</c> already carries on both the IF and the
    /// non-IF load paths.
    /// </summary>
    private async Task<IReadOnlyDictionary<int, TransferOrderLineRemaining>> GetTransferOrderLineRemainingAsync(
        int sourceInternalId, IReadOnlyCollection<int> receivingLineIds)
    {
        if (receivingLineIds.Count == 0) throw OperationalReadError("receipt has no selected receiving lines");
        var query = builderFactory.Create()
            .Select(
                ("tl.id", "LineId"),
                ("item.itemid", "ItemCode"),
                ("item.displayname", "ItemDescription"),
                ("ABS(tl.quantity / NVL(uom.conversionrate, 1))", "QuantityPlanned"),
                ("NVL(tl.quantityshiprecv / NVL(uom.conversionrate, 1), 0)", "QuantityReceived")
            )
            .From("transactionline tl")
            .Join("item", on: "tl.item = item.id")
            .Join("transaction t", on: "tl.transaction = t.id")
            .Join("unitstypeuom uom", on: "tl.units = uom.internalid")
            .WithFilters(
                Equal("t.id", sourceInternalId),
                In("t.recordtype", new[] { "transferorder", "intercompanytransferorder" }),
                Equal("tl.mainline", "F"),
                Equal("tl.transactionlinetype", "RECEIVING"),
                In("tl.id", receivingLineIds)
            ).Build();

        var items = await ReadCompleteAsync<TransferOrderLineRemaining>(query.Query);
        return items.ToDictionary(x => x.LineId);
    }

    public sealed record TransferOrderLineRemaining
    {
        public int LineId { get; init; }
        public string ItemCode { get; init; } = string.Empty;
        public string ItemDescription { get; init; } = string.Empty;
        public decimal QuantityPlanned { get; init; }
        public decimal QuantityReceived { get; init; }
        public decimal QuantityRemaining => QuantityPlanned - QuantityReceived;
    }

    private async Task<IReadOnlyDictionary<int, ItemFulfillmentLineRemainingDTO>> GetItemFulfillmentLineRemainingAsync(int itemFulfillmentId, int sourceId)
    {
        var items = await ReadOperationalFulfillmentAsync(itemFulfillmentId, sourceId);
        return items.ToDictionary(line => line.LineNumber, line => new ItemFulfillmentLineRemainingDTO
        {
            LineNumber = line.LineNumber, ItemCode = line.ItemCode, ItemDescription = line.ItemDescription,
            QuantityPlanned = line.QuantityPlanned, QuantityFulfilled = line.QuantityFulfilled!.Value,
            QuantityReceived = line.QuantityReceived
        });
    }

    const int INVENTORY_STATUS_ID_GOOD = 1;
    const int INVENTORY_STATUS_ID_BAD = 3;
    const int INVENTORY_STATUS_ID_MISSING = 6;

    public async Task<bool> PostItemReceipt(ItemReceiptDTO dto)
    {
        ItemReceiptValidation.Validate(dto);
        // PO transforms need explicit itemreceive=false fillers for unchecked open
        // lines. RESTlet payloads, in contrast, must contain only selected lines.
        if (dto.SourceType != ItemReceiptDTO.SourceTypes.PurchaseOrder)
            dto.Lines = dto.Lines.Where(line => line.IsReceived && line.QuantityAlloted > 0).ToList();

        var uri = dto.SourceType == ItemReceiptDTO.SourceTypes.PurchaseOrder ?
            $"{netsuiteService.GetRestAPIURI}/record/v1/purchaseOrder/{dto.SourceInternalId}/!transform/itemReceipt" :
            $"{netsuiteService.GetRestletURI}?script=1853&deploy=1";

        var replaceInventoryAssignment = dto.SourceType == ItemReceiptDTO.SourceTypes.PurchaseOrder &&
            dto.Lines.Any(line => line.IsReceived && line.QuantityAlloted > 0 && line.IsLocationBinUsed);
        if (replaceInventoryAssignment)
            uri += "?replace=item.inventoryDetail.inventoryAssignment";

        List<(int StatusId, string Payload)> posts = [];
        List<int> completedStatuses = [];

        try
        {
            // A line without a resolved NetSuite line number cannot be posted:
            // orderLine: 0 is always rejected with a 400 that surfaces only a
            // terse "(0)" detail. Fail fast with a message identifying the line.
            var unnumberedLine = dto.Lines.FirstOrDefault(x => x.QuantityOpen > 0 && x.LineNumber <= 0);

            if (unnumberedLine is not null)
            {
                throw new Exception(
                    $"Line '{unnumberedLine.ItemCode}' ({unnumberedLine.ItemDescription}) has no NetSuite " +
                    "line number. Reload the page and retry; if it persists, the source document's " +
                    "lines could not be matched to the receipt.");
            }

            // Over-receipt guard (non-PO only). The form's open quantity is a client-side
            // number and can be stale by the time the operator submits — most notably when
            // another device already received against the same Transfer Order, because such
            // receipts are linked TO→IR and invisible to the IF-based math. Re-read the TO
            // ledger and refuse anything beyond what is left, before any HTTP post, so the
            // failure is an actionable message instead of a terse NetSuite 400. Missing
            // ledger lines fail closed as well; their ceiling cannot be established.
            if (dto.SourceType != ItemReceiptDTO.SourceTypes.PurchaseOrder)
            {
                var fulfillmentId = dto.ItemFulfillmentId!.Value;
                var fulfillmentRemaining = await GetItemFulfillmentLineRemainingAsync(fulfillmentId, dto.SourceInternalId);

                foreach (var line in dto.Lines.Where(x => x.InventoryDetails.Sum(y => y.QuantityAlloted) > 0))
                {
                    if (!fulfillmentRemaining.TryGetValue(line.LineNumber, out var remaining))
                        throw new InvalidOperationException(
                            $"Line '{line.ItemCode}' ({line.ItemDescription}) is not part of Item Fulfillment {fulfillmentId}. " +
                            "Reload the fulfillment and retry.");

                    var allotted = line.InventoryDetails.Sum(detail => detail.QuantityAlloted);
                    if (allotted > remaining.QuantityRemaining)
                        throw new InvalidOperationException(
                            $"Line '{remaining.ItemCode}' ({remaining.ItemDescription}): allotted {allotted} " +
                            $"exceeds the remaining quantity {remaining.QuantityRemaining} for Item Fulfillment {fulfillmentId}. " +
                            "Reload and adjust quantities.");
                }

                var remainingByLineId = await GetTransferOrderLineRemainingAsync(dto.SourceInternalId,
                    dto.Lines.Where(x => x.InventoryDetails.Sum(y => y.QuantityAlloted) > 0)
                        .Select(x => x.LineNumber).Distinct().ToArray());

                foreach (var line in dto.Lines.Where(x => x.InventoryDetails.Sum(y => y.QuantityAlloted) > 0))
                {
                    if (!remainingByLineId.TryGetValue(line.LineNumber, out var remaining))
                        throw OperationalReadError($"source order line {line.LineNumber} is missing from the fresh ledger");

                    var allotted = line.InventoryDetails.Sum(y => y.QuantityAlloted);

                    if (allotted <= remaining.QuantityRemaining)
                        continue;

                    logger.LogWarning(
                        "PostItemReceipt rejected over-receipt on line {LineId} ({ItemCode} {ItemDescription}): " +
                        "allotted {Allotted} exceeds remaining {Remaining} ({Received} already received, " +
                        "{SourceType} {SourceInternalId})",
                        line.LineNumber,
                        remaining.ItemCode,
                        remaining.ItemDescription,
                        allotted,
                        remaining.QuantityRemaining,
                        remaining.QuantityReceived,
                        dto.SourceType,
                        dto.SourceInternalId);

                    throw new InvalidOperationException(
                        $"Line '{remaining.ItemCode}' ({remaining.ItemDescription}): allotted {allotted} " +
                        $"exceeds remaining {remaining.QuantityRemaining} ({remaining.QuantityReceived} already " +
                        "received, possibly from another device). Reload and adjust quantities.");
                }
            }

            // Determine which statuses actually exist in the receipt
            var hasGoodLines = dto.Lines.Any(x => x.IsReceived && x.QuantityAlloted > 0 &&
                x.InventoryDetails.Any(y =>
                    y.QuantityAlloted > 0 && y.Status?.Id == INVENTORY_STATUS_ID_GOOD));

            var hasBadLines = dto.Lines.Any(x => x.IsReceived && x.QuantityAlloted > 0 &&
                x.InventoryDetails.Any(y =>
                    y.QuantityAlloted > 0 && y.Status?.Id == INVENTORY_STATUS_ID_BAD));

            var hasMissingLines = dto.Lines.Any(x => x.IsReceived && x.QuantityAlloted > 0 &&
                x.InventoryDetails.Any(y =>
                    y.QuantityAlloted > 0 && y.Status?.Id == INVENTORY_STATUS_ID_MISSING));

            // Predict which PO lines earlier buckets exhaust, so later transforms
            // do not address a line that has disappeared from their static sublist.
            var exhaustedPOLines = new HashSet<int>();
            var plannedPOQuantities = new Dictionary<int, decimal>();

            // Helper to create the correct payload for the source type
            string CreatePayload(int statusId)
            {
                return dto.SourceType switch
                {
                    ItemReceiptDTO.SourceTypes.PurchaseOrder =>
                        CreatePOJson(dto, statusId, replaceInventoryAssignment, exhaustedPOLines),

                    ItemReceiptDTO.SourceTypes.TransferOrder =>
                        CreateTOJson(dto, statusId),

                    _ =>
                        CreateReturnsJson(dto, statusId)
                };
            }

            void AddPost(bool hasLines, int statusId)
            {
                if (!hasLines)
                    return;

                var payload = CreatePayload(statusId);

                posts.Add((statusId, payload));

                if (dto.SourceType == ItemReceiptDTO.SourceTypes.PurchaseOrder)
                {
                    foreach (var line in dto.Lines.Where(line => line.IsReceived && line.QuantityAlloted > 0))
                    {
                        var quantity = line.InventoryDetails.Where(detail => detail.Status?.Id == statusId)
                            .Sum(detail => detail.QuantityAlloted);
                        plannedPOQuantities.TryGetValue(line.LineNumber, out var earlierQuantity);
                        plannedPOQuantities[line.LineNumber] = earlierQuantity + quantity;
                        if (earlierQuantity + quantity >= line.QuantityOpen)
                            exhaustedPOLines.Add(line.LineNumber);
                    }
                }
            }

            AddPost(hasBadLines, INVENTORY_STATUS_ID_BAD);
            AddPost(hasGoodLines, INVENTORY_STATUS_ID_GOOD);
            AddPost(hasMissingLines, INVENTORY_STATUS_ID_MISSING);

            if (posts.Count == 0)
                throw new InvalidOperationException("No receivable quantities with a valid inventory status were submitted.");

            // Build and validate ALL payloads before the first write, then stop on the
            // first failed bucket. Independent NetSuite receipts cannot be rolled back here.
            foreach (var post in posts)
            {
                try
                {
                    logger.LogInformation(
                        "PostItemReceipt payload ({SourceType}, status {StatusId}) to {Uri}: {Payload}",
                        dto.SourceType, post.StatusId, uri, post.Payload);
                    await netsuiteService.MakeRequest<object>(uri, post.Payload, HttpMethod.Post);
                    completedStatuses.Add(post.StatusId);
                }
                catch (Exception ex)
                {
                    var completed = completedStatuses.Count == 0
                        ? "No earlier status bucket was confirmed successful."
                        : $"Partial receipt: already posted {string.Join(", ", completedStatuses.Select(ReceiptStatusName))}.";
                    throw new InvalidOperationException(
                        $"{completed} {ReceiptStatusName(post.StatusId)} receipt failed: {ex.Message}. " +
                        "Later status buckets were not posted. Check NetSuite Item Receipts before retrying; " +
                        "the failed request may have committed if its response was lost. Reload and receive only the remaining quantities.", ex);
                }
            }
        }
        catch (Exception ex)
        {
            // Preserve validation and payload-construction exceptions before posting.
            if (posts.Count == 0)
            {
                logger.LogWarning(
                    ex,
                    "PostItemReceipt aborted before posting ({SourceType}, uri: {Uri})",
                    dto.SourceType,
                    uri);

                throw;
            }

            logger.LogError(
                ex,
                "PostItemReceipt failed for {SourceType} (uri: {Uri}); confirmed statuses: {CompletedStatuses}",
                dto.SourceType,
                uri,
                string.Join(", ", completedStatuses));

            throw;
        }

        return true;

        //(string goodPayload, string badPayload) = dto.SourceType switch
        //{
        //    ItemReceiptDTO.SourceTypes.PurchaseOrder => (CreatePOJson(dto, true), CreatePOJson(dto, false)),
        //    ItemReceiptDTO.SourceTypes.TransferOrder => (CreateTOJson(dto, true), CreateTOJson(dto, false)),
        //    _ => (CreateReturnsJson(dto, true), CreateReturnsJson(dto, false))
        //};

        //List<Exception> exceptions = [];

        //try
        //{

        //    var hasGoodLines = dto.Lines.Any(x => x.InventoryDetails.Any(y => y.Status?.Id.Equals(INVENTORY_STATUS_ID_GOOD) ?? false));
        //    var hasBadLines = dto.Lines.Any(x => x.InventoryDetails.Any(y => y.Status?.Id.Equals(INVENTORY_STATUS_ID_BAD) ?? false));
        //    var hasMissingLines = dto.Lines.Any(x => x.InventoryDetails.Any(y => y.Status?.Id.Equals(INVENTORY_STATUS_ID_MISSING) ?? false));

        //    List<Task> tasks = [];

        //    if (dto.SourceType.Equals(ItemReceiptDTO.SourceTypes.PurchaseOrder))
        //    {
        //        if (hasGoodLines) tasks.Add(netsuiteService.MakeRequest<object>(uri, goodPayload, HttpMethod.Post));
        //        if (hasBadLines) tasks.Add(netsuiteService.MakeRequest<object>(uri, badPayload, HttpMethod.Post));

        //    }
        //    else
        //    {
        //        if (hasGoodLines) tasks.Add(netsuiteService.MakeRequestOAuth1<object>(uri, goodPayload));
        //        if (hasBadLines) tasks.Add(netsuiteService.MakeRequestOAuth1<object>(uri, badPayload));
        //    }

        //    foreach (Task x in tasks)
        //    {
        //        await x;
        //    }

        //}
        //catch (Exception ex)
        //{
        //    if (!ex.Message.Equals("Empty response from NetSuite API", StringComparison.OrdinalIgnoreCase))
        //        exceptions.Add(new Exception("Error posting items: " + ex.Message));
        //}

        //if (exceptions.Count > 0) throw new Exception(string.Join("\n\n", exceptions.Select(ex => ex.Message)));
        //return true;
    }

    public async Task<BarcodeDTO?> GetBarcodeData(string barcode, int? location, int? preferredVendorSubsidiaryId = null)
    {
        // A location is optional. It scopes quantity and preferred bin. Preferred
        // vendor uses an explicit owning subsidiary when supplied (intercompany STR),
        // otherwise it uses the location's subsidiary.
        //
        // Scoped, the location rides in the JOIN condition so a barcode still resolves for
        // an item with no stock there. It must never ride in the WHERE clause: a predicate
        // on a LEFT JOINed table discards the row, which is why "loc.id = N" used to report
        // valid barcodes as not found.
        //
        // Unscoped, the location-dependent fields are dropped rather than guessed. Preferred
        // bin and vendor would otherwise span every location and subsidiary, fanning a
        // multi-location or multi-subsidiary item into duplicate rows and risking a bin or
        // vendor from the wrong scope.
        var scoped = location > 0;

        var builder = builderFactory.Create()
            .Select(
                ("b.name", nameof(BarcodeNSDTO.Barcode)),
                ("b.custrecord_bpu_item", nameof(BarcodeNSDTO.ItemId)),
                ("item.custitem_dbti_item_group", nameof(BarcodeNSDTO.PurchaseSubcategoryId)),
                ("psc.custrecord_dbti_psc_purchase_category", nameof(BarcodeNSDTO.PurchaseCategoryId)),
                ("item.description", nameof(BarcodeNSDTO.ItemName)),
                ("item.itemId", nameof(BarcodeNSDTO.ItemCode)),
                ("item.weight", nameof(BarcodeNSDTO.ItemWeight)),
                ("uom.internalid", nameof(BarcodeNSDTO.UoMId)),
                ("uom.unitName", nameof(BarcodeNSDTO.UoMName)),
                ("uom.conversionRate", nameof(BarcodeNSDTO.UoMRate)),
                // Unscoped, summing keeps this to one row per barcode. Joining
                // aggregateitemlocation without a location yields one row per stocking
                // location instead.
                (scoped
                    ? "ail.quantityonhand"
                    : "(SELECT SUM(ail.quantityonhand) FROM aggregateitemlocation ail WHERE ail.item = item.id)",
                 nameof(BarcodeNSDTO.QuantityOnHand)),
                (scoped
                    ? "ail.quantityavailable"
                    : "(SELECT SUM(ail.quantityavailable) FROM aggregateitemlocation ail WHERE ail.item = item.id)",
                 nameof(BarcodeNSDTO.QuantityAvailable))
            )
            .From("CUSTOMRECORD_BARCODE_PER_UOM b")
            .Join("unitstypeuom uom", on: "b.custrecord_bpu_uom = uom.internalid")
            .Join("item", "item.id = b.custrecord_bpu_item AND item.unitstype = uom.unitstype")
            .Join("unitstype ut", "ut.id = item.unitstype AND ut.isinactive = 'F'")
            .LeftJoin("CUSTOMRECORD_DBTI_PURCHASE_CATEGORIES psc", on: "psc.id = item.custitem_dbti_item_group")
            .WithFilters(
                Equal("b.name", barcode)
            );

        if (scoped)
        {
            builder = builder
                .LeftJoin("aggregateitemlocation ail", on: $"ail.item = item.id AND ail.location = {location}")
                .LeftJoin("location loc", on: "ail.location = loc.id")
                .LeftJoin($"{SuiteQLFragments.PreferredBin(location)} pb", on: "pb.item = item.id AND pb.location = loc.id")
                .LeftJoin($"{(preferredVendorSubsidiaryId is > 0
                    ? SuiteQLFragments.PreferredVendor(preferredVendorSubsidiaryId)
                    : SuiteQLFragments.PreferredVendorForLocation(location))} pv", on: "pv.item = item.id")
                .Select(
                    ("pb.binnumber", nameof(BarcodeNSDTO.PreferredBin)),
                    ("pv.vendor", nameof(BarcodeNSDTO.PreferredVendorId)),
                    ("BUILTIN.DF(pv.vendor)", nameof(BarcodeNSDTO.PreferredVendorName))
                );
        }

        var response = await netsuiteService.ExecuteSuiteQLQuery<BarcodeNSDTO>(builder.Build().Query);
        var barcodeData = response.items.FirstOrDefault();
        if (barcodeData == null) return null;

        return barcodeData.Adapt(new BarcodeDTO()
        {
            Item = new()
            {
                Id = barcodeData.ItemId,
                PurchaseCategoryId = barcodeData.PurchaseCategoryId,
                PurchaseSubcategoryId = barcodeData.PurchaseSubcategoryId,
                Name = barcodeData.ItemName,
                ItemNumber = barcodeData.ItemCode,
                Weight = barcodeData.ItemWeight,
                QuantityAvailable = barcodeData.QuantityAvailable,
                QuantityOnHand = barcodeData.QuantityOnHand,
                PreferredBin = barcodeData.PreferredBin,
                PreferredVendorId = barcodeData.PreferredVendorId,
                PreferredVendorName = barcodeData.PreferredVendorName,
            },
            UoM = new()
            {
                Id = barcodeData.UoMId,
                Name = barcodeData.UoMName,
                ConversionRate = barcodeData.UoMRate,
            }
        });
    }


    public async Task<ItemFulfillmentPickerResult> GetSTRItemFulfillments(int strId, DataGridIntent intent)
    {
        var pickerTimer = System.Diagnostics.Stopwatch.StartNew();
        intent = intent.Adapt<DataGridIntent>();
        if (intent.Sorts.Count == 0)
            intent.Sorts.Add(DataGridSortUtilities.Descending(nameof(ItemFulfillmentDTO.DateLastModified)));

        var candidatesQuery = builderFactory.Create()
            .Distinct()
            .Select(("t.id", nameof(ItemFulfillmentDTO.Id)))
            .From("transaction t")
            .Join("transactionline ml", on: "ml.transaction = t.id AND ml.mainline = 'T'")
            .WithFilters(
                Equal("t.recordtype", "itemfulfillment"),
                Equal("t.status", "C"),
                Equal("ml.createdfrom", strId))
            .Build();

        var candidatesResponse = await netsuiteService.ExecuteSuiteQLQuery<ItemFulfillmentDTO>(
            candidatesQuery.Query,
            limit: 1000);
        var candidateIds = candidatesResponse.items.Select(item => item.Id).Distinct().ToArray();
        if (candidateIds.Length == 0) return new([], 0, 0);
        if (candidatesResponse.hasMore || candidatesResponse.totalResults > candidateIds.Length)
            throw new InvalidOperationException(
                $"Transfer Order {strId} has more than 1,000 Item Fulfillments; " +
                "the receiving picker cannot verify all remaining quantities safely.");

        PickerReceiptLinks? pickerLinks = null;
        try
        {
            pickerLinks = await ReadPickerReceiptLinksAsync(candidateIds);
        }
        catch (InvalidOperationException exception)
        {
            // A large or unverifiable batch must never be used to decide that an
            // IF has no receipts. The original fresh per-IF reads remain the safe fallback.
            logger.LogWarning(exception,
                "Receiving picker could not batch native receipt links for Transfer Order {TransferOrderId}; verifying each fulfillment separately.", strId);
        }

        PickerSourceMetadata? pickerSource = null;
        try
        {
            pickerSource = await ReadPickerSourceMetadataAsync(strId, candidateIds);
        }
        catch (InvalidOperationException exception)
        {
            // A truncated batch cannot be trusted. Keep the complete per-IF
            // mapping and metadata verification for this request.
            logger.LogWarning(exception,
                "Receiving picker could not batch source metadata for Transfer Order {TransferOrderId}; verifying each fulfillment separately.", strId);
        }

        // Accounting-line totals can count both +INTRANSIT and -inventory rows.
        // Use the same verified operational quantities as the grid and preflight.
        // Verification makes several NetSuite calls per IF. Keep a small bound so
        // a large STR does not serialize every IF, or flood the account with 24+
        // simultaneous verification chains. Each candidate remains independent.
        using var verificationSlots = new SemaphoreSlim(3);
        var checks = candidateIds.Select(async candidateId =>
        {
            await verificationSlots.WaitAsync();
            try
            {
                var lines = await ReadOperationalFulfillmentAsync(candidateId, strId, pickerLinks, pickerSource);
                return (Id: candidateId, Pending: lines.Any(line => line.QuantityOpen > 0), Skipped: false);
            }
            catch (InvalidOperationException exception)
            {
                // Picker discovery is best-effort per candidate: one stale or
                // unverifiable fulfillment must not hide other receivable ones.
                // Selection and posting repeat this verification and still fail
                // closed for the chosen fulfillment.
                logger.LogWarning(exception,
                    "Skipping Item Fulfillment {ItemFulfillmentId} in the receiving picker for Transfer Order {TransferOrderId}; operational lines could not be verified.",
                    candidateId, strId);
                return (Id: candidateId, Pending: false, Skipped: true);
            }
            finally
            {
                verificationSlots.Release();
            }
        }).ToArray();
        var verified = await Task.WhenAll(checks);
        List<int> pendingIds = verified.Where(result => result.Pending).Select(result => result.Id).ToList();
        var skippedUnverifiableCount = verified.Count(result => result.Skipped);
        logger.LogInformation(
            "Receiving picker TO {TransferOrderId}: verified {CandidateCount} IF candidates in {ElapsedMs}ms; {PendingCount} pending, {SkippedCount} unverifiable.",
            strId, candidateIds.Length, pickerTimer.ElapsedMilliseconds, pendingIds.Count, skippedUnverifiableCount);
        if (pendingIds.Count == 0) return new([], 0, skippedUnverifiableCount);

        var query = builderFactory.Create()
            .Select(
                ("t.id", nameof(ItemFulfillmentDTO.Id)),
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(ItemFulfillmentDTO.Date)),
                ("TO_CHAR(t.lastmodifieddate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(ItemFulfillmentDTO.DateLastModified)),
                ("t.tranid", nameof(ItemFulfillmentDTO.ReferenceNumber)),
                ("BUILTIN.DF(t.entity)", nameof(ItemFulfillmentDTO.Vendor)),
                ("s.name", nameof(ItemFulfillmentDTO.Status)),
                ("CONCAT(e.firstname, CONCAT(' ', e.lastname))", nameof(ItemFulfillmentDTO.PreparedBy))
            )
            .From("transaction t")
            .Join("itemfulfillmentstatus s", on: "t.status = s.id")
            .Join("transactionline ml", on: "ml.transaction = t.id AND ml.mainline = 'T'")
            .LeftJoin("employee e", on: "e.id = t.custbody_dbti_prepared_by")
            .WithFilters(
                Equal("t.recordtype", "itemfulfillment"),
                Equal("t.status", "C"),
                Equal("ml.createdfrom", strId),
                In("t.id", pendingIds)
            )
            .WithDatagridIntent(intent)
            .Build();

        var response = await query.ExecuteWithPaging<ItemFulfillmentDTO>(netsuiteService);

        return new(response.items, response.totalResults, skippedUnverifiableCount);
    }

    public async Task<IEnumerable<ItemFulfillmentLineDTO>> GetItemFulfillmentLines(int ifId, DataGridIntent intent)
    {
        var query = builderFactory.Create()
            .Select(
                ("tl.id", nameof(ItemFulfillmentLineDTO.LineNumber)),
                ("item.itemid", nameof(ItemFulfillmentLineDTO.ItemCode)),
                ("tl.item", nameof(ItemFulfillmentLineDTO.ItemId)),
                ("t.id", nameof(ItemFulfillmentLineDTO.ItemFullfillmentId)),
                ("tl.quantity", nameof(ItemFulfillmentLineDTO.QuantityOpen))
            )
            .From("transactionline tl")
            .Join("transaction t", on: "t.id = tl.transaction")
            .Join("item", on: "tl.item = item.id")
            .WithFilters(
                Equal("t.recordtype", "itemfulfillment"),
                Equal("tl.transaction", ifId)
            )
            .WithDatagridIntent(intent)
            .Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<ItemFulfillmentLineDTO>(query.Query);
        return response.items;
    }
    public async Task<(IEnumerable<ItemReceiptDataGridDTO> data, int count)> GetItemReceiptsDatagrid(DataGridIntent intent)
    {
        if (intent.Sorts.Count == 0)
            intent.Sorts.Add(DataGridSortUtilities.Descending(nameof(ItemReceiptDataGridDTO.DateLastModified)));

        var query = CreateItemReceiptsQuery(intent).Build();
        var response = await query.ExecuteWithPaging<ItemReceiptDataGridDTO>(netsuiteService, intent.CancellationToken);
        return (response.items, response.totalResults);
    }

    private SuiteQLQueryBuilder CreateItemReceiptsQuery(DataGridIntent intent)
    {
        intent = intent.Snapshot();
        var receivedDates = ExtractReturnsReceivedDates(intent);
        var includeCompletedReceived = intent.Filters.RemoveAll(filter => filter.Property == "IncludeCompletedReceived") > 0;
        int[] allowedLocations = [-1];
        var locationClaim = httpContext.HttpContext?.User?.FindFirst("com.direcbusiness.wms.nsAllowedLocations")?.Value;
        if (locationClaim is not null)
            allowedLocations = JsonSerializer.Deserialize<int[]>(locationClaim) ?? [-1];

        List<int> allowedSubsidiaries = [];
        var subsidiaryClaim = httpContext.HttpContext?.User?.FindFirst("com.direcbusiness.wms.nsAllowedSubsidiaries")?.Value;
        if (subsidiaryClaim is not null)
            allowedSubsidiaries = JsonSerializer.Deserialize<List<int>>(subsidiaryClaim) ?? [];

        var purchaseOrderEligibility = All(
            Equal("tcf.recordtype", "purchaseorder"),
            In("tcf.status", includeCompletedReceived ? new[] { "B", "D", "E", "F", "G" } : new[] { "B", "D", "E" }),
            Any(IsNull("tcf.custbody_dbti_custom_approval_status"), NotEqual("tcf.custbody_dbti_custom_approval_status", "20")),
            NotNull("allowedpo.sourceid"),
            Any(
                NotEqual("tcf.custbody_dbti_purchase_category", NonTradePurchaseCategoryId),
                In("tcf.custbody_dbti_purchase_subcategory", NonTradeSubcategoryIds)));
        if (allowedSubsidiaries.Count > 0)
            purchaseOrderEligibility.Filters.Add(In("tcf.subsidiary", allowedSubsidiaries));

        var eligibleTransferOrders = Any(
            All(Equal("tcf.recordtype", "intercompanytransferorder"), In("tcf.tosubsidiary", allowedSubsidiaries)),
            All(Equal("tcf.recordtype", "transferorder"), In("tcf.subsidiary", allowedSubsidiaries)));
        var strEligibility = All(
            In("tcf.recordtype", new[] { "transferorder", "intercompanytransferorder" }),
            In("tcf.status", includeCompletedReceived ? new[] { "F", "E", "G" } : new[] { "F", "E" }),
            NotEqual("tcf.custbody_dbti_transfer_category", 3),
            NotEqual("tcf.custbody_dbti_transfer_category", 4),
            In("tcf.transferlocation", allowedLocations),
            eligibleTransferOrders);
        var returnsTransferScope = allowedSubsidiaries.Count > 0
            ? eligibleTransferOrders
            : In("tcf.recordtype", new[] { "transferorder", "intercompanytransferorder" });
        var returnsEligibility = All(
            In("tcf.recordtype", new[] { "transferorder", "intercompanytransferorder" }),
            In("tcf.status", includeCompletedReceived ? new[] { "F", "E", "G" } : new[] { "F", "E" }),
            Any(Equal("tcf.custbody_dbti_transfer_category", 3), Equal("tcf.custbody_dbti_transfer_category", 4)),
            In("tcf.transferlocation", allowedLocations),
            returnsTransferScope);

        var query = builderFactory.Create()
            .Distinct()
            .Select(
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(ItemReceiptDataGridDTO.Date)),
                ("TO_CHAR(t.lastmodifieddate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(ItemReceiptDataGridDTO.DateLastModified)),
                ("t.id", nameof(ItemReceiptDataGridDTO.Id)),
                ("CASE WHEN NVL(t.custbody_wms_print_count, 0) >= 1 THEN 'Printed' ELSE 'For Printing' END", nameof(ItemReceiptDataGridDTO.PrintStatus)),
                ("t.tranid", nameof(ItemReceiptDataGridDTO.ReferenceNumber)),
                ("BUILTIN.DF(t.entity)", nameof(ItemReceiptDataGridDTO.Vendor)),
                ("categ.name", nameof(ItemReceiptDataGridDTO.TransferCategory)),
                ("tcf.tranid", nameof(ItemReceiptDataGridDTO.CreatedFrom)),
                ("tcf.id", nameof(ItemReceiptDataGridDTO.CreatedFromId)),
                ("BUILTIN.DF(tl.location)", nameof(ItemReceiptDataGridDTO.ToLocation)), //swapped with FromLocation to match the correct field in the datagrid
                ("BUILTIN.DF(t.transferlocation)", nameof(ItemReceiptDataGridDTO.FromLocation)) 
            )
            .From("transaction t")
            .Join("transactionline tl", "tl.transaction = t.id AND tl.mainline = 'T'")
            .LeftJoin("CUSTOMLIST_DBTI_TRANSFER_CATEGORY_LIST categ", "t.custbody_dbti_transfer_category = categ.id")
            .LeftJoin("transaction tcf", "tl.createdfrom = tcf.id")
            .LeftJoin(AllowedPurchaseOrderLinesSql(allowedLocations), "allowedpo.sourceid = tcf.id")
            .WithFilters(
                Equal("t.recordtype", "itemreceipt"),
                Any(purchaseOrderEligibility, strEligibility, returnsEligibility)
            )
            .WithFromOrToSubsidiaries(httpContext, "t")
            .WithPropertyMap(nameof(ItemReceiptDataGridDTO.Date), "t.trandate")
            .WithPropertyMap("Status", "BUILTIN.DF(tcf.status)")
            .WithDatagridIntent(intent);
        ApplyReturnsReceivedDates(query, receivedDates, "tcf.id");
        return query;
    }

    private static List<AppFilterDescriptor> ExtractReturnsReceivedDates(DataGridIntent intent)
    {
        var dates = intent.Filters.Where(filter => filter.Property is "ReturnsReceivedDate" or "ReceivedDate").ToList();
        intent.Filters.RemoveAll(filter => filter.Property is "ReturnsReceivedDate" or "ReceivedDate");
        foreach (var date in dates) date.Property = "receivedir.trandate";
        return dates;
    }

    private void ApplyReturnsReceivedDates(SuiteQLQueryBuilder query, List<AppFilterDescriptor> dates, string sourceId)
    {
        if (dates.Count == 0) return;

        // NetSuite rejects correlated EXISTS. A unique source-id derived table is
        // the supported semi-join shape: no row fan-out and no extra HTTP reads.
        var sources = builderFactory.Create()
            .Distinct()
            .Select(("receivedline.createdfrom", "sourceid"))
            .From("transaction receivedir")
            .Join("transactionline receivedline", "receivedline.transaction = receivedir.id AND receivedline.mainline = 'T'")
            .WithFilters(Equal("receivedir.recordtype", "itemreceipt"))
            .WithFilters([.. dates])
            .Build();
        query.Join($"({sources.Query}) receivedsources", $"receivedsources.sourceid = {sourceId}");
    }


    private static string ReceiptStatusName(int statusId) => statusId switch
    {
        INVENTORY_STATUS_ID_GOOD => "GOOD",
        INVENTORY_STATUS_ID_BAD => "BAD/CONFISCATED",
        INVENTORY_STATUS_ID_MISSING => "MISSING",
        _ => statusId.ToString()
    };

    private string CreateReturnsJson(ItemReceiptDTO dto, bool isGood) => CreateTOJson(dto, isGood);
    private string CreateReturnsJson(ItemReceiptDTO dto, int statusId) => CreateTOJson(dto, statusId);
    private string CreateTOJson(ItemReceiptDTO dto, bool isGood)
    {
        int statusId = isGood ? INVENTORY_STATUS_ID_GOOD : INVENTORY_STATUS_ID_BAD;
        var lines = dto.Lines.Where(x => x.InventoryDetails.Any(y => y.Status?.Id == statusId));

        var obj = new
        {
            transferOrderId = dto.SourceInternalId,
            transferCategory = isGood ? 1 : 2,
            custbody_dbti_created_in_wms = true,
            custbody_dbti_prepared_by = dto.PreparedById,
            receiverEmployeeId = dto.PreparedById,
            fulfillmentId = dto.ItemFulfillmentId,
            memo = dto.Remarks,
            lines = lines.Where(x => x.QuantityAlloted > 0).Select(line =>
            {
                return new
                {
                    orderLine = line.LineNumber,
                    quantity = line.InventoryDetails.Sum(x => x.Status?.Id == statusId ? x.QuantityAlloted : 0),
                    inventoryDetail = line.InventoryDetails.Where(x => x.Status?.Id == statusId && x.QuantityAlloted > 0).Select(y => new
                    {
                        binNumber = y.Bin?.BinNumber,
                        inventoryStatus = statusId,
                        quantity = y.QuantityAlloted
                    })
                };
            })
        };
        return JsonSerializer.Serialize(obj, JSON_OPTS);
    }
    private string CreateTOJson(ItemReceiptDTO dto, int statusId)
    {
        var lines = dto.Lines.Where(x => x.InventoryDetails.Any(y => y.Status?.Id == statusId));

        // Mirrors the restlet contract proven by the mobile path
        // (TransferOrderIRRestletPayloadDTO.CreateForItemReceiptRestlet):
        // no binNumber in inventoryDetail, rate 0 for bad items only, and
        // recWeight/actualWeight on every line.
        var obj = new
        {
            transferOrderId = dto.SourceInternalId,
            transferCategory = statusId switch
            {
                INVENTORY_STATUS_ID_GOOD => 1,
                INVENTORY_STATUS_ID_BAD => 3,
                INVENTORY_STATUS_ID_MISSING => 5,
                _ => throw new ArgumentOutOfRangeException(nameof(statusId), statusId, "Unsupported inventory status for transfer-order receipt.")
            },
            custbody_dbti_created_in_wms = true,
            custbody_dbti_prepared_by = dto.PreparedById,
            receiverEmployeeId = dto.PreparedById,
            fulfillmentId = dto.ItemFulfillmentId,
            memo = dto.Remarks,
            lines = lines.Where(x => x.QuantityAlloted > 0).Select(line =>
            {
                var quantity = line.InventoryDetails.Sum(x => x.Status?.Id == statusId ? x.QuantityAlloted : 0);

                return new
                {
                    orderLine = line.LineNumber,
                    quantity,
                    recWeight = line.WeightPerItem * quantity,
                    actualWeight = line.WeightActual,
                    rate = statusId == INVENTORY_STATUS_ID_BAD ? 0m : (decimal?)null,
                    inventoryDetail = line.InventoryDetails.Where(x => x.Status?.Id == statusId && x.QuantityAlloted > 0).Select(y => new
                    {
                        inventoryStatus = statusId,
                        quantity = y.QuantityAlloted
                    })
                };
            })
        };
        return JsonSerializer.Serialize(obj, JSON_OPTS);
    }
    private string CreatePOJson(ItemReceiptDTO dto, bool isGood)
    {
        int statusId = isGood ? INVENTORY_STATUS_ID_GOOD : INVENTORY_STATUS_ID_BAD;
        var lines = dto.Lines
            .Where(x => x.QuantityPlanned > x.QuantityReceived)
            .GroupBy(x => x.LineNumber)
            .Select(g => g.First());

        var obj = new
        {
            defaultValues = new {
                itemfulfillment = dto.ItemFulfillmentId
            },
            custbody_dbti_created_in_wms = true,
            custbody_dbti_receiving_category = isGood ? 1 : 2,
            custbody_dbti_prepared_by = dto.PreparedById,
            custbody_dbti_received_by = dto.PreparedById,
            item = new
            {
                items = dto.Lines.Select(line =>
                {
                    decimal lineQuantity = line.InventoryDetails.Sum(x => x.Status?.Id == statusId ? x.QuantityAlloted : 0);
                    bool isItemReceived = line.IsReceived && lineQuantity > 0 && line.InventoryDetails.Any(x => x.Status?.Id == statusId);

                    return new
                    {
                        itemreceive = isItemReceived,
                        orderLine = line.LineNumber,
                        quantity = isItemReceived ? lineQuantity : (decimal?)null,
                        custcol_dbti_actual_weight = isItemReceived ? line.WeightActual : (decimal?)null,
                        rate = isItemReceived && isGood ? (decimal?)null : 0,
                        inventoryDetail = isItemReceived ? new
                        {
                            inventoryAssignment = new
                            {
                                items = line.InventoryDetails.Where(x =>
                                    x.Status?.Id == statusId && x.QuantityAlloted > 0).Select(x =>
                                new
                                {
                                    inventoryStatus = statusId,
                                    binNumber = x.Bin?.Id,
                                    quantity = x.QuantityAlloted
                                })
                            }
                        } : null,
                        location = isItemReceived ? line.LocationId : (int?)null
                    };
                })
            },
            memo = "Created via WMS"
        };

        return JsonSerializer.Serialize(obj, JSON_OPTS);
    }

    private string CreatePOJson(ItemReceiptDTO dto, int statusId, bool replaceInventoryAssignment, HashSet<int>? exhaustedLines = null)
    {
        var lines = dto.Lines
            .Where(x => x.QuantityPlanned > x.QuantityReceived && !(exhaustedLines?.Contains(x.LineNumber) ?? false))
            .GroupBy(x => x.LineNumber)
            .Select(g => g.First());
        var isGood = statusId == INVENTORY_STATUS_ID_GOOD;
        var isMissing = statusId == INVENTORY_STATUS_ID_MISSING;

        var obj = new
        {
            defaultValues = new
            {
                itemfulfillment = dto.ItemFulfillmentId
            },
            custbody_dbti_created_in_wms = true,
            custbody_dbti_receiving_category = isMissing ? 5 : isGood ? 1 : 2,
            custbody_dbti_prepared_by = dto.PreparedById,
            custbody_dbti_received_by = dto.PreparedById,
            memo = dto.Remarks,
            item = new
            {
                items = lines.Select(line =>
                {
                    decimal lineQuantity = line.InventoryDetails.Sum(x => x.Status?.Id == statusId ? x.QuantityAlloted : 0);
                    bool isItemReceived = line.IsReceived && lineQuantity > 0 && line.InventoryDetails.Any(x => x.Status?.Id == statusId);

                    return new
                    {
                        itemreceive = isItemReceived,
                        orderLine = line.LineNumber,
                        quantity = isItemReceived ? lineQuantity : (decimal?)null,
                        custcol_dbti_actual_weight = isItemReceived ? line.WeightActual : (decimal?)null,
                        rate = isItemReceived && isGood ? (decimal?)null : 0,
                        // When the transform replaces inventory assignments, every item entry
                        // must include the sub-resource. Unreceived fillers get an empty list;
                        // never forward stale allocations from an unchecked line.
                        inventoryDetail = isItemReceived || replaceInventoryAssignment ? new
                        {
                            inventoryAssignment = new
                            {
                                items = line.InventoryDetails.Where(x =>
                                    isItemReceived && x.Status?.Id == statusId && x.QuantityAlloted > 0).Select(x =>
                                new
                                {
                                    inventoryStatus = statusId,
                                    binNumber = x.Bin?.Id,
                                    quantity = x.QuantityAlloted
                                })
                            }
                        } : null,
                        location = isItemReceived ? line.LocationId : (int?)null
                    };
                })
            },
            //memo = "Created via WMS"
        };

        return JsonSerializer.Serialize(obj, JSON_OPTS);
    }

    public async Task<(IEnumerable<PurchaseOrderStatusDTO>, int)> GetPurchaseOrderStatuses(DataGridIntent intent)
    {
        var query = builderFactory.Create()
            .Select(
                ("s.name", nameof(PurchaseOrderStatusDTO.Name)),
                ("s.id", nameof(PurchaseOrderStatusDTO.Id))
            )
            .From("purchaseorderstatus s")
            .WithDatagridIntent(intent)
            .Build();

        var response = await query.ExecuteWithPaging<PurchaseOrderStatusDTO>(netsuiteService);
        return (response.items, response.totalResults);
    }

    public async Task<(IEnumerable<TransferOrderStatusDTO>, int)> GetTransferOrderStatuses(DataGridIntent intent)
    {
        var query = builderFactory.Create()
            .Select(
                ("s.name", nameof(TransferOrderStatusDTO.Name)),
                ("s.id", nameof(TransferOrderStatusDTO.Id))
            )
            .From("transferorderstatus s")
            .WithDatagridIntent(intent)
            .Build();

        var response = await query.ExecuteWithPaging<TransferOrderStatusDTO>(netsuiteService);
        return (response.items, response.totalResults);
    }

    readonly JsonSerializerOptions JSON_OPTS = new JsonSerializerOptions()
    {
        PropertyNamingPolicy = null,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };
}
