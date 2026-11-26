using Application.DataTransferObjects.Transactions.Commons.NS;
using Application.DataTransferObjects.Transactions.Commons.NS.Request;
using Application.UseCases.Commands.Transaction.Packing.NS.TransferOrder;
using Application.UseCases.Queries.Transaction.Packing.NS.TransferOrder;
using Application.UseCases.Queries.Transaction.Packing.STR;
using MediatR;
using Web.BlazorServer.Handlers.Repositories.Transaction.Packing.ItemReceipt;
using Web.BlazorServer.ViewModels.Transaction.Packing.ItemReceipt;

namespace Web.BlazorServer.Handlers.Implementations.Transaction.Packing.ItemReceipt;

public class ItemReceiptPackingHandler(ISender sender) : IItemReceiptPackingHandler
{
    public async Task<ItemReceiptPackingVM?> GetItemReceiptSourceAsync(string docEntry)
    {
        var header = await sender.Send(new GetPackingStockTransferRequestQry(docEntry));
        if (header is null) return null;

        var lines = (await sender.Send(new GetTransferOrderLineQry(new TransferOrderLineRequestDTO
        {
            OrderNumber = docEntry
        }))).ToList();

        return new()
        {
            SourceType = ItemReceiptPackingVM.SourceTypes.TransferOrder,
            CreatedFrom = header.ReferenceNumber,
            Department = "Operations",
            LocationId = header.LocationId,
            Location = header.Location,
            TransferLocation = header.TransferLocation,
            IsTripTicketExempt = header.IsTripTicketExempt,
            Subsidiary = header.FromSubsidiary,
            ToSubsidiary = header.ToSubsidiary,
            Date = header.Date,
            SourceInternalId = lines.FirstOrDefault()?.NetsuiteOrderInternalId ?? header.Id,
            Lines = [.. lines.Select(MapToVm)]
        };
    }

    public async Task<bool> PostItemFulfillment(ItemReceiptPackingVM data)
    {
        var sourceLines = (await sender.Send(new GetTransferOrderLineQry(new TransferOrderLineRequestDTO
        {
            OrderNumber = data.CreatedFrom
        }))).ToList();

        var submittedLines = data.Lines.ToDictionary(line => line.LineNumber);

        var dto = sourceLines
            .Where(x => !IsCompleted(x))
            .SelectMany(line =>
            {
                submittedLines.TryGetValue(line.LineSequenceNumber, out var submittedLine);

                var quantityOpen = GetRemainingQuantity(line.LineQuantity, line.QuantityAlreadyShipped, line.UoMRate);
                var goodQty = submittedLine is not null && submittedLine.IsReceived ? submittedLine.QuantityGood : 0;
                var badQty = submittedLine is not null && submittedLine.IsReceived ? submittedLine.QuantityBad : 0;

                var entries = new List<PostTransferOrderDTO>
                {
                    MapToDto(line, submittedLine, data.IsTripTicketExempt, isBad: true)
                };

                if (goodQty > 0 || badQty < quantityOpen)
                {
                    entries.Add(MapToDto(line, submittedLine, data.IsTripTicketExempt, isBad: false));
                }

                return entries;
            })
            .ToList();

        var result = await sender.Send(new PostTransferOrderIFCmd(dto));
        if (!result.Success)
        {
            throw new Exception(result.ErrorMessage);
        }

        return result.Data == true;
    }

    private static ItemReceiptLinePackingVM MapToVm(TransferOrderLineDTO dto)
    {
        var quantityPlanned = ConvertQuantity(dto.LineQuantity, dto.UoMRate);
        var quantityOpen = GetRemainingQuantity(dto.LineQuantity, dto.QuantityAlreadyShipped, dto.UoMRate);
        var quantityPacked = ConvertQuantity(dto.LineQuantityPacked, dto.UoMRate);
        var quantityBackOrdered = ConvertQuantity(dto.LineQuantityBackOrdered, dto.UoMRate);

        return new()
        {
            IsReceived = true,
            IsLocationBinUsed = IsNetSuiteTrue(dto.LocationUsedBin),
            LineNumber = dto.LineSequenceNumber,
            PrefferedBinAssignmentId = dto.NetsuiteMaterialPrefferedBinId,
            VendorAssignedBinId = dto.NetsuiteMaterialVendorAssignedBin,
            ItemCode = dto.MaterialCode,
            ItemDescription = dto.MaterialName,
            UoM = dto.UoMName,
            Location = dto.LocationName,
            QuantityAvailable = dto.LocationItemQuantityAvailable,
            QuantityPlanned = quantityPlanned,
            QuantityCommitted = dto.LineQuantityCommitted / (dto.UoMRate > 0 ? dto.UoMRate : 1m),
            QuantityBackOrdered = quantityBackOrdered,
            QuantityOpen = quantityOpen,
            QuantityReceived = quantityPacked
        };
    }

    private static PostTransferOrderDTO MapToDto(TransferOrderLineDTO dto, ItemReceiptLinePackingVM? submittedLine, bool isTripTicketExempt, bool isBad)
    {
        var scannedQuantity = submittedLine is not null && submittedLine.IsReceived
            ? isBad ? submittedLine.QuantityBad : submittedLine.QuantityGood
            : 0;

        var quantityPlanned = ConvertQuantity(dto.LineQuantity, dto.UoMRate);
        var quantityPacked = ConvertQuantity(dto.LineQuantityPacked, dto.UoMRate);
        var quantityOpen = GetRemainingQuantity(dto.LineQuantity, dto.QuantityAlreadyShipped, dto.UoMRate);

        return new()
        {
            NetsuiteOrderInternalId = dto.NetsuiteOrderInternalId,
            OrderNumber = dto.OrderNumber,
            OrderType = dto.OrderType,
            OrderStatus = dto.OrderStatus,
            IsTripTicketExempt = isTripTicketExempt,
            TransferCategory = dto.TransferCategory,
            NetsuiteFromLocationInternalId = dto.NetsuiteFromLocationInternalId,
            NetsuiteToLocationInternalId = dto.NetsuiteToLocationInternalId,
            NetsuiteFromSubsidiaryInternalId = dto.NetsuiteFromSubsidiaryInternalId,
            NetsuiteSubsidiaryDefaultBOInternalId = dto.NetsuiteSubsidiaryDefaultBOInternalId,
            NetsuitePrefferedBadBinId = dto.NetsuitePrefferedBadBinId,
            NetsuiteToSubsidiaryInternalId = dto.NetsuiteToSubsidiaryInternalId,
            NetsuiteSubsidiaryInternalId = dto.NetsuiteSubsidiaryInternalId,
            NetsuiteLocationInternalId = dto.NetsuiteLocationInternalId,
            LocationName = dto.LocationName,
            LocationUsedBin = dto.LocationUsedBin,
            IsLocationUsedBin = IsNetSuiteTrue(dto.LocationUsedBin),
            LineSequenceNumber = dto.LineSequenceNumber,
            TransactionLineType = dto.TransactionLineType,
            NetsuiteMaterialInternalId = dto.NetsuiteMaterialInternalId,
            MaterialCode = dto.MaterialCode,
            MaterialName = dto.MaterialName,
            MaterialWeight = dto.MaterialWeight,
            NetsuiteMaterialPrefferedBinId = dto.NetsuiteMaterialPrefferedBinId,
            NetsuiteMaterialVendorAssignedBin = dto.NetsuiteMaterialVendorAssignedBin,
            LineQuantity = dto.LineQuantity,
            LineQuantityPacked = dto.LineQuantityPacked,
            LineQuantityBackOrdered = dto.LineQuantityBackOrdered,
            IsClosed = dto.IsClosed,
            QuantityAlreadyShipped = dto.QuantityAlreadyShipped,
            NetsuiteUoMInternalId = dto.NetsuiteUoMInternalId,
            UoMName = dto.UoMName,
            UoMRate = dto.UoMRate,
            NetsuiteOrderCreatedDate = dto.NetsuiteOrderCreatedDate,
            NSLineQuantity = quantityPlanned,
            NSLineQuantityPacked = quantityOpen,
            NSLineQuantityShipped = quantityPacked,
            ScanCount = scannedQuantity > 0 ? 1 : 0,
            ScannedQuantity = scannedQuantity,
            ScannedWeight = 0,
            TotalWeight = scannedQuantity * dto.MaterialWeight,
            TotalQuantity = quantityOpen,
            IsBad = isBad,
            AlreadyFulfilled = scannedQuantity == quantityOpen,
            OverScanned = scannedQuantity > quantityOpen
        };
    }

    private static decimal ConvertQuantity(decimal quantity, decimal uoMRate) =>
        uoMRate == 0 ? quantity : quantity / uoMRate;

    private static decimal GetRemainingQuantity(decimal quantity, decimal alreadyShippedQuantity, decimal uoMRate) =>
        Math.Max(0, ConvertQuantity(quantity - alreadyShippedQuantity, uoMRate));

    private static bool IsLineClosed(TransferOrderLineDTO line) =>
        string.Equals(line.IsClosed, "T", StringComparison.OrdinalIgnoreCase);

    private static bool IsCompleted(TransferOrderLineDTO line) =>
        IsLineClosed(line) || GetRemainingQuantity(line.LineQuantity, line.QuantityAlreadyShipped, line.UoMRate) <= 0;

    private static bool IsNetSuiteTrue(string value) =>
        value.Equals("T", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("true", StringComparison.OrdinalIgnoreCase);
}
