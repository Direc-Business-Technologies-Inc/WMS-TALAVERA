using Application.DataTransferObjects.Transactions.Packing.VendorReturnAuthorization;
using Application.UseCases.Repositories.Integration.Others;
using Application.UseCases.Repositories.Integration.Transaction.Packing;
using Database.Libraries.Repositories;
using Integration.NS.DataTransferObjects.Packing;
using Integration.NS.DataTransferObjects.Packing.Returns;
using Integration.NS.DataTransferObjects.Packing.STR;
using Integration.NS.DataTransferObjects.Packing.VendorReturnAuthorization;
using Integration.NS.Helpers;
using Integration.NS.Services;
using Microsoft.AspNetCore.Http;
using Shared.Entities;
using Shared.Libraries.Utilities;
using static Shared.Libraries.Utilities.DataGridFilterUtilities;

namespace Integration.NS.Implementations.Transactions.Packing;

internal class VendorReturnAuthorizationPackingIntegration(
    INetSuiteApiClientService netsuiteService,
    ISqlQueryManager sqlQuery,
    IHttpContextAccessor httpContextAccessor,
    SuiteQLQueryBuilderFactoryService builderFactory,
    Integration.NS.Implementations.Others.Caching.GridResultCache? readCache = null) : IVendorReturnAuthorizationPackingIntegration
{
    public Task<(IEnumerable<VendorReturnAuthorizationDataGridDTO> Data, int Count)> GetPackingVendorReturnAuthorizationsList(DataGridIntent intent, int subsidiaryId, bool includeReceived = false)
    {
        intent = intent.Snapshot();
        return readCache is null ? ReadListAsync(intent, subsidiaryId, includeReceived)
            : readCache.ReadAsync("Packing", nameof(GetPackingVendorReturnAuthorizationsList), intent,
                ct => { var snapshot = intent.Snapshot(); snapshot.CancellationToken = ct; return ReadListAsync(snapshot, subsidiaryId, includeReceived); },
                intent.CancellationToken, false, subsidiaryId, includeReceived);
    }

    private async Task<(IEnumerable<VendorReturnAuthorizationDataGridDTO> Data, int Count)> ReadListAsync(DataGridIntent intent, int subsidiaryId, bool includeReceived)
    {

        if (intent.Sorts.Count == 0) intent.Sorts.Add(DataGridSortUtilities.Descending(nameof(VendorReturnAuthorizationPackingDataGridNSDTO.DateLastModified)));
        var query = builderFactory.Create()
            .Select(
                ("t.id", nameof(VendorReturnAuthorizationPackingDataGridNSDTO.Id)),
                ("t.tranid", nameof(VendorReturnAuthorizationPackingDataGridNSDTO.ReferenceNumber)),
                ("BUILTIN.DF(t.custbody_dbti_purchase_category)", nameof(VendorReturnAuthorizationPackingDataGridNSDTO.PurchaseCategory)),
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(VendorReturnAuthorizationPackingDataGridNSDTO.Date)),
                ("TO_CHAR(t.lastmodifieddate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(VendorReturnAuthorizationPackingDataGridNSDTO.DateLastModified)),
                ("BUILTIN.DF(t.subsidiary)", nameof(VendorReturnAuthorizationPackingDataGridNSDTO.SourceSubsidiary)),
                ("BUILTIN.DF(t.tosubsidiary)", nameof(VendorReturnAuthorizationPackingDataGridNSDTO.DestinationSubsidiary)),
                ("BUILTIN.DF(tl.location)", nameof(VendorReturnAuthorizationPackingDataGridNSDTO.Location)),
                ("BUILTIN.DF(t.transferlocation)", nameof(VendorReturnAuthorizationPackingDataGridNSDTO.TransferLocation)),
                ("s.name", nameof(VendorReturnAuthorizationPackingDataGridNSDTO.Status)),
                ("t.memo", nameof(VendorReturnAuthorizationPackingDataGridNSDTO.Remarks)),
                ("NVL(ifprint.forprintingcount, 0)", nameof(VendorReturnAuthorizationDataGridDTO.ForPrintingIFCount)),
                ("NVL(ifprint.printedcount, 0)", nameof(VendorReturnAuthorizationDataGridDTO.PrintedIFCount)),
                ("NVL(ifprint.singlefulfillmentid, 0)", nameof(VendorReturnAuthorizationDataGridDTO.SingleFulfillmentId)),
                ("CASE WHEN openpk.packtran IS NULL THEN 0 ELSE 1 END", nameof(VendorReturnAuthorizationDataGridDTO.PendingPackLinesCount))
            )
            .From("transaction t")
            .Join("transactionline tl", on: "tl.transaction = t.id")
            .LeftJoin(SuiteQLFragments.PackingFulfillmentPrintCounts, "ifprint.sourceid = t.id")
            .Join("entity e", on: "t.entity = e.id")
            .LeftJoin("VendorReturnAuthorizationStatus s", "s.id = t.status")
            .LeftJoin(SuiteQLFragments.PendingPackingLines("quantityshiprecv"), on: SuiteQLFragments.PendingPackingLinesJoinPredicate)
            .WithFilters(
                Equal("tl.mainline", "T"),
                Equal("t.subsidiary", subsidiaryId))
            .WithFilters(PackingVendorReturnAuthorizationFilters(includeReceived))
            .WithFilters(SuiteQLFragments.PackingQueueOrPrintableLabel())
            .WithDatagridIntent(intent, new Dictionary<string, string>
            {
                [nameof(VendorReturnAuthorizationPackingDataGridNSDTO.Date)] = "t.trandate",
                [nameof(VendorReturnAuthorizationDataGridDTO.ForPrintingIFCount)] = "NVL(ifprint.forprintingcount, 0)",
                [nameof(VendorReturnAuthorizationDataGridDTO.PrintedIFCount)] = "NVL(ifprint.printedcount, 0)",
                [nameof(VendorReturnAuthorizationDataGridDTO.SingleFulfillmentId)] = "NVL(ifprint.singlefulfillmentid, 0)",
                [nameof(VendorReturnAuthorizationDataGridDTO.PendingPackLinesCount)] = "CASE WHEN openpk.packtran IS NULL THEN 0 ELSE 1 END"
            })
            .Build();

        var response = await query.ExecuteWithPaging<VendorReturnAuthorizationPackingDataGridNSDTO>(netsuiteService, intent.CancellationToken);

        return (response.items.Select(MapDataGridDto), response.totalResults);
    }

    public async Task<VendorReturnAuthorizationInfoDTO?> GetPackingVendorReturnAuthorization(string id)
    {
        var query = builderFactory.Create()
            .Select(
                ("t.id", nameof(VendorReturnAuthorizationPackingHeaderNSDTO.Id)),
                ("NVL(tte.id, 0)", nameof(VendorReturnAuthorizationPackingHeaderNSDTO.TripTicketExemptionId)),
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(VendorReturnAuthorizationPackingHeaderNSDTO.Date)),
                ("t.tranid", nameof(VendorReturnAuthorizationPackingHeaderNSDTO.ReferenceNumber)),
                ("BUILTIN.DF(t.subsidiary)", nameof(VendorReturnAuthorizationPackingHeaderNSDTO.FromSubsidiary)),
                ("tl.location", nameof(VendorReturnAuthorizationPackingHeaderNSDTO.LocationId)),
                ("BUILTIN.DF(tl.location)", nameof(VendorReturnAuthorizationPackingHeaderNSDTO.Location)),
                ("BUILTIN.DF(t.transferlocation)", nameof(VendorReturnAuthorizationPackingHeaderNSDTO.TransferLocation)),
                ("CONCAT(em.firstname,CONCAT(' ',em.lastname))", nameof(VendorReturnAuthorizationPackingHeaderNSDTO.PreparedBy))
            )
            .From("transaction t")
            .Join("transactionline tl", on: "tl.transaction = t.id")
            .Join("entity e", on: "t.entity = e.id")
            .InnerJoin(SuiteQLFragments.PendingPackingLines("quantityshiprecv"), on: SuiteQLFragments.PendingPackingLinesJoinPredicate)
            .LeftJoin("employee em", "t.custbody_dbti_prepared_by = em.id")
            .LeftJoin("customrecord_dbti_trip_ticket_exemption tte", "tte.custrecord_dbti_tte_from_location = tl.location AND tte.custrecord_dbti_tte_to_location = t.transferlocation AND tte.isinactive = 'F'")
            .WithFilters(
                Equal("t.tranid", id),
                Equal("tl.mainline", "T"))
            .WithFilters(PackingVendorReturnAuthorizationFilters())
            .Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<VendorReturnAuthorizationPackingHeaderNSDTO>(query.Query, query.Limit, query.Offset);
        var nsdto = response.items?.FirstOrDefault();

        return nsdto is null ? null : MapInfoDto(nsdto);
    }

    public async Task<bool?> GetTripTicketExemption(string tranid)
    {
        if (string.IsNullOrWhiteSpace(tranid)) return null;

        // No packing filters here on purpose. Exemption belongs to the location pair, so it must
        // still resolve when the order has advanced past the packing screen's filters. Reusing
        // GetPackingVendorReturnAuthorization would return null in exactly that case and the
        // caller would post a Packed ship status for an exempt order.
        var query = builderFactory.Create()
            .Select(
                ("NVL(MIN(tte.id), 0)", nameof(TripTicketExemptionNSDTO.ExemptionId)))
            .From("transaction t")
            .Join("transactionline tl", on: "tl.transaction = t.id")
            .LeftJoin("customrecord_dbti_trip_ticket_exemption tte", SuiteQLFragments.TripTicketExemptionJoin)
            .WithFilters(
                Equal("t.tranid", tranid),
                Equal("tl.mainline", "T"),
                In("t.recordtype", new string[] { "vendorreturnauthorization" }))
            .GroupBy("t.id")
            .Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<TripTicketExemptionNSDTO>(query.Query, query.Limit, query.Offset);
        var row = response.items?.FirstOrDefault();

        return row is null ? null : row.ExemptionId != 0;
    }

    /// <summary>
    /// Loads packing lines for one vendor return authorization by wrapping the
    /// NS_VendorReturnAuthorization_Get_Items script as a derived table.
    /// <para>
    /// Shape notes for the script (kept here, not in the .sql, because a
    /// <c>--</c> comment in a script is silently fatal — see
    /// <c>SuiteQLText.StripComments</c>):
    /// the ba and ibq derived tables each collapse to one row per
    /// (vendor, location) and (item, location) via GROUP BY on a MIN().
    /// Without those GROUP BYs they fan a single transaction line out into
    /// several rows when the vendor has multiple bin-assignment records, or
    /// the item has multiple preferred bins at the location. The mobile app
    /// posts every row back, and two body entries with the same orderLine are
    /// invalid for the !transform/itemFulfillment POST. The ba join also
    /// matches the line location, so a bin assigned at another location never
    /// resolves onto the line.
    /// </para>
    /// </summary>
    public async Task<(IEnumerable<VendorReturnAuthorizationLineDTO> Data, int Count)> GetPackingVendorReturnAuthorizationLines(string id, DataGridIntent intent)
    {
        var mobileLineQuery = sqlQuery.ResolveSuiteQLScript(
            "NS_VendorReturnAuthorization_Get_Items",
            new Dictionary<string, string>
            {
                ["tranid"] = id
            });

        var query = builderFactory.Create()
            .Select(
                ("q.MaterialCode", nameof(VendorReturnAuthorizationPackingLineNSDTO.ItemCode)),
                ("q.MaterialName", nameof(VendorReturnAuthorizationPackingLineNSDTO.ItemDescription)),
                ("q.UoMName", nameof(VendorReturnAuthorizationPackingLineNSDTO.UoM)),
                ("q.LocationName", nameof(VendorReturnAuthorizationPackingLineNSDTO.Warehouse)),
                ("q.LocationItemQuantityAvailable", nameof(VendorReturnAuthorizationPackingLineNSDTO.QuantityAvailable)),
                ("q.LocationItemQuantityOnHand", nameof(VendorReturnAuthorizationPackingLineNSDTO.QuantityOnHand)),
                ("q.LineQuantity", nameof(VendorReturnAuthorizationPackingLineNSDTO.QuantityPlanned)),
                ("q.LineQuantityPacked", nameof(VendorReturnAuthorizationPackingLineNSDTO.QuantityReceived))
            )
            .From($"({mobileLineQuery}) q")
            .WithDatagridIntent(intent)
            .Build();

        var response = await query.ExecuteWithPaging<VendorReturnAuthorizationPackingLineNSDTO>(netsuiteService);

        return (response.items.Select(MapLineDto), response.totalResults);
    }

    private static AppFilterDescriptor[] PackingVendorReturnAuthorizationFilters(bool includeReceived = false)
    {
        return
        [
            Equal("t.recordtype", "vendorreturnauthorization"),
            In("t.status", includeReceived ? new string[] { "B", "E", "F", "G" } : new string[] { "B", "E" })
        ];
    }

    private static VendorReturnAuthorizationDataGridDTO MapDataGridDto(VendorReturnAuthorizationPackingDataGridNSDTO nsdto)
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

    private static VendorReturnAuthorizationInfoDTO MapInfoDto(VendorReturnAuthorizationPackingHeaderNSDTO nsdto)
    {
        return new()
        {
            Id = nsdto.Id,
            Date = nsdto.Date,
            ReferenceNumber = nsdto.ReferenceNumber,
            FromSubsidiary = nsdto.FromSubsidiary,
            LocationId = nsdto.LocationId,
            Location = nsdto.Location,
            TransferLocation = nsdto.TransferLocation,
            IsTripTicketExempt = nsdto.TripTicketExemptionId != 0,
            PreparedBy = nsdto.PreparedBy,
        };
    }

    private static VendorReturnAuthorizationLineDTO MapLineDto(VendorReturnAuthorizationPackingLineNSDTO nsdto)
    {
        return new()
        {
            ItemCode = nsdto.ItemCode,
            ItemDescription = nsdto.ItemDescription,
            UoM = nsdto.UoM,
            Warehouse = nsdto.Warehouse,
            QuantityAvailable = nsdto.QuantityAvailable,
            QuantityOnHand = nsdto.QuantityOnHand,
            QuantityPlanned = nsdto.QuantityPlanned,
            QuantityReceived = nsdto.QuantityReceived,
        };
    }
}
