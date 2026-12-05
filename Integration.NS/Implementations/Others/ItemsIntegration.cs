using Application.DataTransferObjects.Others;
using Application.UseCases.Repositories.Integration.Others;
using Integration.NS.DataTransferObjects.Others;
using Integration.NS.Helpers;
using Integration.NS.Services;
using Mapster;
using Shared.Entities;
using Shared.Libraries.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Integration.NS.Implementations.Others;

public class ItemsIntegration(
    INetSuiteApiClientService netsuiteService,
    SuiteQLQueryBuilderFactoryService builderFactory) : IItemsIntegration
{
    public async Task<ItemsDTO?> GetItem(string id, CancellationToken ct = default)
    {
        var query = builderFactory.Create()
            .Select(
                ("(SELECT SUM(quantityonhand) FROM aggregateitemlocation WHERE item = item.id)", nameof(ItemsNSDTO.QuantityOnHand)),
                ("(SELECT SUM(quantityavailable) FROM aggregateitemlocation WHERE item = item.id)", nameof(ItemsNSDTO.QuantityAvailable)),
                ("itemid", nameof(ItemsNSDTO.ItemNumber)),
                ("id", nameof(ItemsNSDTO.Id)),
                ("displayname", nameof(ItemsNSDTO.Name)),
                ("usebins", nameof(ItemsNSDTO.UseBins)),
                ("description", nameof(ItemsNSDTO.Description)),
                ("purchaseunit", nameof(ItemsNSDTO.PurchaseUnitId)),
                ("saleunit", nameof(ItemsNSDTO.SaleUnitId)),
                ("stockunit", nameof(ItemsNSDTO.StockUnitId)),
                ("BUILTIN.DF(purchaseunit)", nameof(ItemsNSDTO.PurchaseUnitName)),
                ("BUILTIN.DF(saleunit)", nameof(ItemsNSDTO.SaleUnitName)),
                ("BUILTIN.DF(stockunit)", nameof(ItemsNSDTO.StockUnitName)),
                ("u1.conversionrate", nameof(ItemsNSDTO.SaleUnitRate)),
                ("u2.conversionrate", nameof(ItemsNSDTO.StockUnitRate)),
                ("u3.conversionrate", nameof(ItemsNSDTO.PurchaseUnitRate))
            )
            .From("item")
            .LeftJoin("unitsTypeUom u1", on: "u1.internalid = i.saleunit")
            .LeftJoin("unitsTypeUom u2", on: "u2.internalid = i.stockunit")
            .LeftJoin("unitsTypeUom u3", on: "u3.internalid = i.purchaseunit")
            .WithFilters(
                DataGridFilterUtilities.Equal("itemid", id)
            )
            .Build();

        var result = await netsuiteService.ExecuteSuiteQLQuery<ItemsNSDTO>(query.Query, query.Limit, query.Offset, ct);
        var nsdto = result.items.FirstOrDefault();
        if (nsdto is null) return null;

        return ConvertItemNSDTO(nsdto);
    }

    public async Task<(IEnumerable<ItemsDTO> Data, int Count)> GetItemsByLocationDataGridAsync(DataGridIntent intent, int location, int? subsidiary = null, CancellationToken ct = default)
    {
        var builder = builderFactory.Create()
            .Select(
                ("i.itemid", nameof(ItemsNSDTO.ItemNumber)),
                ("i.id", nameof(ItemsNSDTO.Id)),
                ("psc.custrecord_dbti_psc_purchase_category", nameof(ItemsNSDTO.PurchaseCategoryId)),
                ("i.custitem_dbti_item_group", nameof(ItemsNSDTO.PurchaseSubcategoryId)),
                ("i.displayname", nameof(ItemsNSDTO.Name)),
                ("i.description", nameof(ItemsNSDTO.Description)),
                ("i.purchaseunit", nameof(ItemsNSDTO.PurchaseUnitId)),
                ("i.usebins", nameof(ItemsNSDTO.UseBins)),
                ("i.saleunit", nameof(ItemsNSDTO.SaleUnitId)),
                ("i.stockunit", nameof(ItemsNSDTO.StockUnitId)),
                ("BUILTIN.DF(i.purchaseunit)", nameof(ItemsNSDTO.PurchaseUnitName)),
                ("BUILTIN.DF(i.saleunit)", nameof(ItemsNSDTO.SaleUnitName)),
                ("BUILTIN.DF(i.stockunit)", nameof(ItemsNSDTO.StockUnitName)),
                ("u1.conversionrate", nameof(ItemsNSDTO.SaleUnitRate)),
                ("u2.conversionrate", nameof(ItemsNSDTO.StockUnitRate)),
                ("u3.conversionrate", nameof(ItemsNSDTO.PurchaseUnitRate)),
                ("ail.quantityonhand", nameof(ItemsNSDTO.QuantityOnHand)),
                ("ail.quantityavailable", nameof(ItemsNSDTO.QuantityAvailable)),
                ("pb.binnumber", nameof(ItemsNSDTO.PreferredBin))
            )
            .From("item i")
            .LeftJoin("CUSTOMRECORD_DBTI_PURCHASE_CATEGORIES psc", on: "psc.id = i.custitem_dbti_item_group")
            .LeftJoin("aggregateitemlocation ail", on:"ail.item = i.id")
            .LeftJoin("location loc", on:"ail.location = loc.id")
            .LeftJoin("unitsTypeUom u1", on: "u1.internalid = i.saleunit")
            .LeftJoin("unitsTypeUom u2", on: "u2.internalid = i.stockunit")
            .LeftJoin("unitsTypeUom u3", on: "u3.internalid = i.purchaseunit")
            .LeftJoin($"{SuiteQLFragments.PreferredBin(location)} pb", on: "pb.item = i.id");

        // The PreferredVendor subquery yields one row per item+subsidiary, so
        // joining it unscoped duplicates multi-subsidiary items. Only consumers
        // that scope a subsidiary (STR/RTS) get the join; others (ITR, Inventory
        // Adjustment) keep the duplicate-free pre-vendor result shape.
        if (subsidiary.HasValue)
        {
            builder = builder
                .LeftJoin($"{SuiteQLFragments.PreferredVendor(subsidiary.Value)} pv", on: "pv.item = i.id")
                .Select(
                    ("pv.vendor", nameof(ItemsNSDTO.PreferredVendorId)),
                    ("BUILTIN.DF(pv.vendor)", nameof(ItemsNSDTO.PreferredVendorName))
                );
        }

        var query = builder
            .WithFilter(DataGridFilterUtilities.Equal("loc.id", location))
            .WithDatagridIntent(intent)
            .Build();

        var result = await query.ExecuteWithPaging<ItemsNSDTO>(netsuiteService, ct);

        return (result.items.Select(ConvertItemNSDTO), result.totalResults);
    }

    public async Task<(IEnumerable<ItemsDTO> Data, int Count)> GetItemsDataGridAsync(DataGridIntent intent, CancellationToken ct = default)
    {
        var query = builderFactory.Create()
            .Select(
                ("(SELECT SUM(quantityonhand) FROM aggregateitemlocation WHERE item = i.id)", nameof(ItemsNSDTO.QuantityOnHand)),
                ("(SELECT SUM(quantityavailable) FROM aggregateitemlocation WHERE item = i.id)", nameof(ItemsNSDTO.QuantityAvailable)),
                ("i.itemid", nameof(ItemsNSDTO.ItemNumber)),
                ("i.id", nameof(ItemsNSDTO.Id)),
                ("psc.custrecord_dbti_psc_purchase_category", nameof(ItemsNSDTO.PurchaseCategoryId)),
                ("i.custitem_dbti_item_group", nameof(ItemsNSDTO.PurchaseSubcategoryId)),
                ("i.displayname", nameof(ItemsNSDTO.Name)),
                ("i.description", nameof(ItemsNSDTO.Description)),
                ("i.usebins", nameof(ItemsNSDTO.UseBins)),
                ("i.purchaseunit", nameof(ItemsNSDTO.PurchaseUnitId)),
                ("i.saleunit", nameof(ItemsNSDTO.SaleUnitId)),
                ("i.stockunit", nameof(ItemsNSDTO.StockUnitId)),
                ("BUILTIN.DF(i.purchaseunit)", nameof(ItemsNSDTO.PurchaseUnitName)),
                ("BUILTIN.DF(i.saleunit)", nameof(ItemsNSDTO.SaleUnitName)),
                ("BUILTIN.DF(i.stockunit)", nameof(ItemsNSDTO.StockUnitName)),
                ("u1.conversionrate", nameof(ItemsNSDTO.SaleUnitRate)),
                ("u2.conversionrate", nameof(ItemsNSDTO.StockUnitRate)),
                ("u3.conversionrate", nameof(ItemsNSDTO.PurchaseUnitRate))
            )
            .From("item i")
            .LeftJoin("CUSTOMRECORD_DBTI_PURCHASE_CATEGORIES psc", on: "psc.id = i.custitem_dbti_item_group")
            .LeftJoin("unitsTypeUom u1", on: "u1.internalid = i.saleunit")
            .LeftJoin("unitsTypeUom u2", on: "u2.internalid = i.stockunit")
            .LeftJoin("unitsTypeUom u3", on: "u3.internalid = i.purchaseunit")
            .WithDatagridIntent(intent)
            .Build();

        var result = await query.ExecuteWithPaging<ItemsNSDTO>(netsuiteService, ct);

        return (result.items.Select(ConvertItemNSDTO), result.totalResults);
    }

    public async Task<(IEnumerable<ItemUnitDTO> Data, int Count)> GetItemUnits(ItemsDTO item, DataGridIntent intent, CancellationToken ct = default)
    {
        return await GetItemUnits(item.Id, intent, ct);
    }

    public async Task<(IEnumerable<ItemUnitDTO> Data, int Count)> GetItemUnits(int itemId, DataGridIntent intent, CancellationToken ct = default)
    {
        var query = builderFactory.Create()
            .Select(
                ("uom.internalid", nameof(ItemUnitDTO.Id)),
                ("uom.unitname", nameof(ItemUnitDTO.Name)),
                ("uom.abbreviation", nameof(ItemUnitDTO.Abbreviation)),
                ("uom.conversionrate", nameof(ItemUnitDTO.ConversionRate))
            )
            .From("unitsTypeUom uom")
            .Join("item i", "i.unitstype = uom.unitstype")
            .Join("unitstype ut", "ut.id = i.unitstype AND ut.isinactive = 'F'")
            .WithDatagridIntent(intent)
            .WithFilter(DataGridFilterUtilities.Equal("i.id", itemId))
            .Build();

        var result = await query.ExecuteWithPaging<ItemUnitDTO>(netsuiteService, ct);
        return (result.items, result.totalResults);
    }

    private ItemsDTO ConvertItemNSDTO(ItemsNSDTO nsdto)
    {
        var dto = nsdto.Adapt<ItemsDTO>();
        dto.StockUnit = new ItemUnitDTO()
        {
            Name = nsdto.StockUnitName,
            ConversionRate = nsdto.StockUnitRate,
            Id = nsdto.StockUnitId
        };
        dto.PurchaseUnit = new ItemUnitDTO()
        {
            Name = nsdto.PurchaseUnitName,
            ConversionRate = nsdto.PurchaseUnitRate,
            Id = nsdto.PurchaseUnitId
        };
        dto.SaleUnit = new ItemUnitDTO()
        {
            Name = nsdto.PurchaseUnitName,
            ConversionRate = nsdto.PurchaseUnitRate,
            Id = nsdto.PurchaseUnitId
        };
        return dto;
    }
}
