using Application.DataTransferObjects.Transactions.Packing;
using Application.DataTransferObjects.Transactions.Packing.Returns;
using Application.UseCases.Repositories.Integration.Others;
using Application.UseCases.Repositories.Integration.Transaction.Packing;
using Database.Libraries.Repositories;
using Integration.NS.DataTransferObjects.Packing;
using Integration.NS.DataTransferObjects.Packing.Returns;
using Integration.NS.DataTransferObjects.Packing.STR;
using Integration.NS.Helpers;
using Integration.NS.Services;
using Microsoft.AspNetCore.Http;
using Shared.Entities;
using Shared.Libraries.Utilities;
using static Shared.Libraries.Utilities.DataGridFilterUtilities;

namespace Integration.NS.Implementations.Transactions.Packing;

internal class ReturnPackingIntegration(
    INetSuiteApiClientService netsuiteService,
    IHttpContextAccessor httpContextAccessor,
    ISqlQueryManager sqlQuery,
    SuiteQLQueryBuilderFactoryService builderFactory,
    Integration.NS.Implementations.Others.Caching.GridResultCache? readCache = null) : IReturnPackingIntegration
{
    public Task<(IEnumerable<ReturnsDataGridDTO> Data, int Count)> GetPackingReturnsList(DataGridIntent intent, int subsidiaryId, bool includeReceived = false)
    {
        intent = intent.Snapshot();
        return readCache is null ? ReadListAsync(intent, subsidiaryId, includeReceived)
            : readCache.ReadAsync("Packing", nameof(GetPackingReturnsList), intent,
                ct => { var snapshot = intent.Snapshot(); snapshot.CancellationToken = ct; return ReadListAsync(snapshot, subsidiaryId, includeReceived); },
                intent.CancellationToken, false, subsidiaryId, includeReceived);
    }

    private async Task<(IEnumerable<ReturnsDataGridDTO> Data, int Count)> ReadListAsync(DataGridIntent intent, int subsidiaryId, bool includeReceived)
    {
        if (intent.Sorts.Count == 0) intent.Sorts.Add(DataGridSortUtilities.Descending(nameof(ReturnPackingDataGridNSDTO.DateLastModified)));

        var query = builderFactory.Create()
            .Select(
                ("t.id", nameof(ReturnPackingDataGridNSDTO.Id)),
                ("t.tranid", nameof(ReturnPackingDataGridNSDTO.ReferenceNumber)),
                ("BUILTIN.DF(t.custbody_dbti_purchase_category)", nameof(ReturnPackingDataGridNSDTO.PurchaseCategory)),
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(ReturnPackingDataGridNSDTO.Date)),
                ("TO_CHAR(t.lastmodifieddate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(ReturnPackingDataGridNSDTO.DateLastModified)),
                ("BUILTIN.DF(t.subsidiary)", nameof(ReturnPackingDataGridNSDTO.SourceSubsidiary)),
                ("BUILTIN.DF(t.tosubsidiary)", nameof(ReturnPackingDataGridNSDTO.DestinationSubsidiary)),
                ("BUILTIN.DF(tl.location)", nameof(ReturnPackingDataGridNSDTO.Location)),
                ("BUILTIN.DF(t.transferlocation)", nameof(ReturnPackingDataGridNSDTO.TransferLocation)),
                ("s.name", nameof(ReturnPackingDataGridNSDTO.Status)),
                ("t.memo", nameof(ReturnPackingDataGridNSDTO.Remarks)),
                ("NVL(ifprint.forprintingcount, 0)", nameof(ReturnsDataGridDTO.ForPrintingIFCount)),
                ("NVL(ifprint.printedcount, 0)", nameof(ReturnsDataGridDTO.PrintedIFCount)),
                ("NVL(ifprint.singlefulfillmentid, 0)", nameof(ReturnsDataGridDTO.SingleFulfillmentId)),
                ("CASE WHEN openpk.packtran IS NULL THEN 0 ELSE 1 END", nameof(ReturnsDataGridDTO.PendingPackLinesCount))
            )
            .From("transaction t")
            .Join("transactionline tl", on: "tl.transaction = t.id")
            .LeftJoin(SuiteQLFragments.PackingFulfillmentPrintCounts, "ifprint.sourceid = t.id")
            .LeftJoin("transferorderstatus s", on: "s.id = t.status")
            .LeftJoin(SuiteQLFragments.PendingPackingLines(), on: SuiteQLFragments.PendingPackingLinesJoinPredicate)
            .WithFilters(
                Equal("tl.mainline", "T"),
                Equal("t.subsidiary", subsidiaryId))
            .WithFilters(PackingReturnsFilters(includeReceived))
            .WithFilters(SuiteQLFragments.PackingQueueOrPrintableLabel(sourceTracksPickedState: true))
            .WithDatagridIntent(intent, new Dictionary<string, string>
            {
                [nameof(ReturnPackingDataGridNSDTO.Date)] = "t.trandate",
                [nameof(ReturnsDataGridDTO.ForPrintingIFCount)] = "NVL(ifprint.forprintingcount, 0)",
                [nameof(ReturnsDataGridDTO.PrintedIFCount)] = "NVL(ifprint.printedcount, 0)",
                [nameof(ReturnsDataGridDTO.SingleFulfillmentId)] = "NVL(ifprint.singlefulfillmentid, 0)",
                [nameof(ReturnsDataGridDTO.PendingPackLinesCount)] = "CASE WHEN openpk.packtran IS NULL THEN 0 ELSE 1 END"
            })
            .Build();

        var response = await query.ExecuteWithPaging<ReturnPackingDataGridNSDTO>(netsuiteService, intent.CancellationToken);

        return (response.items.Select(MapDataGridDto), response.totalResults);
    }

    public async Task<ReturnsInfoDTO?> GetPackingReturn(string id)
    {
        var query = builderFactory.Create()
            .Select(
                ("t.id", nameof(ReturnPackingHeaderNSDTO.Id)),
                ("NVL(tte.id, 0)", nameof(ReturnPackingHeaderNSDTO.TripTicketExemptionId)),
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(ReturnPackingHeaderNSDTO.Date)),
                ("t.tranid", nameof(ReturnPackingHeaderNSDTO.ReferenceNumber)),
                ("BUILTIN.DF(t.subsidiary)", nameof(ReturnPackingHeaderNSDTO.FromSubsidiary)),
                ("BUILTIN.DF(t.tosubsidiary)", nameof(ReturnPackingHeaderNSDTO.ToSubsidiary)),
                ("tl.location", nameof(ReturnPackingHeaderNSDTO.LocationId)),
                ("BUILTIN.DF(tl.location)", nameof(ReturnPackingHeaderNSDTO.Location)),
                ("BUILTIN.DF(t.transferlocation)", nameof(ReturnPackingHeaderNSDTO.TransferLocation)),
                ("BUILTIN.DF(t.custbody_dbti_transfer_category)", nameof(ReturnPackingHeaderNSDTO.TransferCategory)),
                ("CONCAT(e.firstname,CONCAT(' ',e.lastname))", nameof(ReturnPackingHeaderNSDTO.PreparedBy))
            )
            .From("transaction t")
            .Join("transactionline tl", on: "tl.transaction = t.id")
            .InnerJoin(SuiteQLFragments.PendingPackingLines(), on: SuiteQLFragments.PendingPackingLinesJoinPredicate)
            .LeftJoin("employee e", "t.custbody_dbti_prepared_by = e.id")
            .LeftJoin("customrecord_dbti_trip_ticket_exemption tte", "tte.custrecord_dbti_tte_from_location = tl.location AND tte.custrecord_dbti_tte_to_location = t.transferlocation AND tte.isinactive = 'F'")
            .WithFilters(
                Equal("t.tranid", id),
                Equal("tl.mainline", "T"))
            .WithFilters(PackingReturnsFilters())
            .Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<ReturnPackingHeaderNSDTO>(query.Query, query.Limit, query.Offset);
        var nsdto = response.items?.FirstOrDefault();

        return nsdto is null ? null : MapInfoDto(nsdto);
    }

    public async Task<bool?> GetTripTicketExemption(string tranid)
    {
        if (string.IsNullOrWhiteSpace(tranid)) return null;

        // No packing filters here on purpose. Exemption belongs to the location pair, so it must
        // still resolve when the order has advanced past the packing screen's filters. Reusing
        // GetPackingReturn would return null in exactly that case and the caller would post a
        // Packed ship status for an exempt order.
        var query = builderFactory.Create()
            .Select(
                ("NVL(MIN(tte.id), 0)", nameof(TripTicketExemptionNSDTO.ExemptionId)))
            .From("transaction t")
            .Join("transactionline tl", on: "tl.transaction = t.id")
            .LeftJoin("customrecord_dbti_trip_ticket_exemption tte", SuiteQLFragments.TripTicketExemptionJoin)
            .WithFilters(
                Equal("t.tranid", tranid),
                Equal("tl.mainline", "T"),
                In("t.recordtype", new string[] { "intercompanytransferorder", "transferorder" }))
            .GroupBy("t.id")
            .Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<TripTicketExemptionNSDTO>(query.Query, query.Limit, query.Offset);
        var row = response.items?.FirstOrDefault();

        return row is null ? null : row.ExemptionId != 0;
    }

    /// <summary>
    /// Loads packing lines for one return by wrapping the
    /// NS_TO_x_Return_x_Packing_Get_Items script as a derived table.
    /// <para>
    /// Shape notes for the script (kept here, not in the .sql, because a
    /// <c>--</c> comment in a script is silently fatal — see
    /// <c>SuiteQLText.StripComments</c>):
    /// the ibq and ba derived tables each collapse to one row per
    /// (item, location) and (item, subsidiary, location) via GROUP BY on a
    /// MIN(). Without those GROUP BYs they fan a single transaction line out
    /// into several rows when the item has multiple preferred bins at the
    /// location, or the preferred vendor has multiple bin-assignment records
    /// there. The mobile app posts every row back, and two body entries with
    /// the same orderLine are invalid for the !transform/itemFulfillment POST.
    /// </para>
    /// </summary>
    public async Task<(IEnumerable<ReturnsLineDTO> Data, int Count)> GetPackingReturnLines(string id, DataGridIntent intent)
    {
        var mobileLineQuery = sqlQuery.ResolveSuiteQLScript(
            "NS_TO_x_Return_x_Packing_Get_Items",
            new Dictionary<string, string>
            {
                ["tranid"] = id
            });

        var query = builderFactory.Create()
            .Select(
                ("q.MaterialCode", nameof(ReturnPackingLineNSDTO.ItemCode)),
                ("q.MaterialName", nameof(ReturnPackingLineNSDTO.ItemDescription)),
                ("q.UoMName", nameof(ReturnPackingLineNSDTO.UoM)),
                ("q.LocationName", nameof(ReturnPackingLineNSDTO.Warehouse)),
                ("q.LocationItemQuantityAvailable", nameof(ReturnPackingLineNSDTO.QuantityAvailable)),
                ("q.LineQuantity", nameof(ReturnPackingLineNSDTO.QuantityPlanned)),
                ("q.LineQuantityPacked", nameof(ReturnPackingLineNSDTO.QuantityReceived)),
                ("q.LineQuantityBackOrdered", nameof(ReturnPackingLineNSDTO.QuantityBackOrdered)),
                ("q.TransferCategory", nameof(ReturnPackingLineNSDTO.TransferCategory))
            )
            .From($"({mobileLineQuery}) q")
            .WithDatagridIntent(intent)
            .Build();

        var response = await query.ExecuteWithPaging<ReturnPackingLineNSDTO>(netsuiteService);

        return (response.items.Select(MapLineDto), response.totalResults);
    }

    private static AppFilterDescriptor[] PackingReturnsFilters(bool includeReceived = false)
    {
        return
        [
            In("t.recordtype", new string[] { "intercompanytransferorder", "transferorder" }),
            In("t.custbody_dbti_transfer_category", new string[] { "3", "4" }),
            In("t.status", includeReceived ? new string[] { "B", "D", "E", "F", "G" } : new string[] { "B", "D", "E" })
        ];
    }

    private static ReturnsDataGridDTO MapDataGridDto(ReturnPackingDataGridNSDTO nsdto)
    {
        return new()
        {
            Id = nsdto.Id,
            ForPrintingIFCount = nsdto.ForPrintingIFCount,
            PrintedIFCount = nsdto.PrintedIFCount,
            SingleFulfillmentId = nsdto.SingleFulfillmentId,
            PendingPackLinesCount = nsdto.PendingPackLinesCount,
            ReferenceNumber = nsdto.ReferenceNumber,
            PurchaseCategory = nsdto.PurchaseCategory,
            Date = nsdto.Date,
            SourceSubsidiary = nsdto.SourceSubsidiary,
            DestinationSubsidiary = nsdto.DestinationSubsidiary,
            Location = nsdto.Location,
            TransferLocation = nsdto.TransferLocation,
            Status = nsdto.Status,
            Remarks = nsdto.Remarks
        };
    }

    private static ReturnsInfoDTO MapInfoDto(ReturnPackingHeaderNSDTO nsdto)
    {
        return new()
        {
            Id = nsdto.Id,
            Date = nsdto.Date,
            ReferenceNumber = nsdto.ReferenceNumber,
            FromSubsidiary = nsdto.FromSubsidiary,
            ToSubsidiary = nsdto.ToSubsidiary,
            LocationId = nsdto.LocationId,
            Location = nsdto.Location,
            TransferLocation = nsdto.TransferLocation,
            TransferCategory = nsdto.TransferCategory,
            IsTripTicketExempt = nsdto.TripTicketExemptionId != 0,
            PreparedBy = nsdto.PreparedBy,
        };
    }

    private static ReturnsLineDTO MapLineDto(ReturnPackingLineNSDTO nsdto)
    {
        return new()
        {
            ItemCode = nsdto.ItemCode,
            ItemDescription = nsdto.ItemDescription,
            UoM = nsdto.UoM,
            Warehouse = nsdto.Warehouse,
            QuantityAvailable = nsdto.QuantityAvailable,
            QuantityPlanned = nsdto.QuantityPlanned,
            QuantityReceived = nsdto.QuantityReceived,
            QuantityBackOrdered = nsdto.QuantityBackOrdered,
            // Header-level field projected onto every line: the category is a property of the
            // order, not the item, and the packing guard in PostReturnsIFCmd reads it per line.
            TransferCategory = nsdto.TransferCategory,
        };
    }

    public async Task<(IEnumerable<PackedItemFulfillmentDTO> Data, int Count)> GetPackedItemFulfillments(DataGridIntent intent)
    {
        var query = CreatePackedItemFulfillmentsQuery(intent).Build();
        var response = await query.ExecuteWithPaging<PackedItemFulfillmentDTO>(netsuiteService, intent.CancellationToken);
        return (response.items, response.totalResults);
    }

    public Task<Application.DataTransferObjects.Transactions.PrintStatusCountsDTO> GetPackingPrintStatusCounts(DataGridIntent intent, CancellationToken ct = default)
    {
        intent = intent.Snapshot();
        return readCache is null ? ReadCountsAsync(intent, ct)
            : readCache.ReadAsync("Packing", nameof(GetPackingPrintStatusCounts), intent,
                sharedCt => ReadCountsAsync(intent.Snapshot(), sharedCt), ct, false);
    }

    private async Task<Application.DataTransferObjects.Transactions.PrintStatusCountsDTO> ReadCountsAsync(DataGridIntent intent, CancellationToken ct)
    {
        var query = CreatePackedItemFulfillmentsQuery(intent)
            .BuildPrintStatusCounts("t.id", "t.custbody_wms_print_count", "tcf.custbody_dbti_custom_approval_status");
        var response = await query.ExecuteWithPaging<Application.DataTransferObjects.Transactions.PrintStatusCountsDTO>(netsuiteService, ct);
        return response.items.Single();
    }

    private SuiteQLQueryBuilder CreatePackedItemFulfillmentsQuery(DataGridIntent intent)
    {
        return builderFactory.Create()
            .Select(
                ("t.id", nameof(PackedItemFulfillmentDTO.Id)),
                ("t.custbody_wms_print_count", nameof(PackedItemFulfillmentDTO.PrintCount)),
                ("t.tranid", nameof(PackedItemFulfillmentDTO.ReferenceNumber)),
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(PackedItemFulfillmentDTO.Date)),
                ("TO_CHAR(t.LastModifiedDate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(PackedItemFulfillmentDTO.DateLastModified)),
                ("BUILTIN.DF(t.custbody_dbti_transfer_category)", nameof(PackedItemFulfillmentDTO.TransferCategory)),
                ("BUILTIN.DF(tl.createdfrom)", nameof(PackedItemFulfillmentDTO.CreatedFrom)),
                ("COALESCE(v.altname, BUILTIN.DF(t.custbody_dbti_return_to_vendor))", nameof(PackedItemFulfillmentDTO.Vendor)),
                ("tcf.id", nameof(PackedItemFulfillmentDTO.CreatedFromId))
            )
            .From("transaction t")
            .Join("transactionline tl", "tl.mainline = 'T' and tl.transaction = t.id")
            .LeftJoin("transaction tcf", "tcf.id = tl.createdfrom")
            .LeftJoin("vendor v", "v.id = t.custbody_dbti_return_to_vendor")
            .WithFilters(
                Equal("t.recordtype", "itemfulfillment"),
                Equal("t.custbody_dbti_print_label", "T")
            )
            .WithPropertyMap(nameof(PackedItemFulfillmentDTO.Date), "t.trandate")
            .WithPropertyMap(nameof(PackedItemFulfillmentDTO.CreatedFromId), "tcf.id")
            .WithCurrentSourceSubsidiary(httpContextAccessor, "t")
            .WithDatagridIntent(intent);
    }
}
