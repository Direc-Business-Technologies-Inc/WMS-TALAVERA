using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Web.BlazorServer.Components.Base;
using Radzen;
using Radzen.Blazor.Rendering;
using Shared.Entities;
using Shared.Libraries.Utilities;
using Web.BlazorServer.Components.Custom;
using Web.BlazorServer.Components.Pages.Transaction.Others.BarcodeScanning;
using Web.BlazorServer.Components.Shared.Abstraction;
using Web.BlazorServer.Handlers.Implementations.Others;
using Web.BlazorServer.Handlers.Repositories.Others;
using Web.BlazorServer.Handlers.Repositories.Transaction.InventoryAdjustment;
using Web.BlazorServer.Services.Repositories;
using Web.BlazorServer.ViewModels.Others;
using Web.BlazorServer.ViewModels.Transaction.InventoryAdjustment;
using Web.BlazorServer.ViewModels.Transaction.Receiving;
using Web.BlazorServer.ViewModels.Transaction.StockTransferRequest;
using Web.BlazorServer.ViewModels.Transaction.SupplierReturn;

namespace Web.BlazorServer.Components.Pages.Transaction.InventoryAdjustment.Components.InventoryAdjustmentForm;

public partial class InventoryAdjustmentForm
{
    SubmitOnce SubmitOnce { get; } = new();
    bool IsSubmitting => SubmitOnce.IsSubmitting;
    [Parameter][EditorRequired] public required InventoryAdjustmentVM Model { get; set; }
    [Parameter][EditorRequired] public EditContext EditContext { get; set; }
    [Parameter] public EventCallback<InventoryAdjustmentVM> OnSubmit { get; set; }
    [Parameter] public EventCallback<InventoryAdjustmentVM> OnSecondaryActionClicked { get; set; }
    [Parameter] public EventCallback<InventoryAdjustmentVM> OnReturnClicked { get; set; }
    [Parameter] public string ReturnString { get; set; } = "Return";
    [Parameter] public string SubmitString { get; set; } = "Submit";
    [Parameter] public string SecondaryActionString { get; set; } = "Action";
    [Parameter] public bool ReadOnly { get; set; } = false;
    [Parameter] public bool Disabled { get; set; } = false;
    [Parameter] public bool Issue { get; set; } = false;

    AppTable<InventoryAdjustmentLineVM> LinesTable = default!;
    DataGridSettings TableSettings { get; set; } = new();
    [Inject] ISubsidiaryHandler subsidiaryHandler { get; set; } = default!;
    [Inject] ILocationHandler locationHandler { get; set; } = default!;
    [Inject] IItemsHandler itemsHandler { get; set; } = default!;
    [Inject] IBusinessAccountHandler accountHandler { get; set; } = default!;
    [Inject] IDepartmentHandler departmentHandler { get; set; } = default!;
    [Inject] IInventoryAdjustmentHandler adjustmentHandler { get; set; } = default!;
    [Inject] IGridSettingsService GridSettingsService { get; set; } = default!;

    public string ActionGetSubsidiaries => "Get Subsidiaries";
    public string ActionGetLocations => "Get Locations";
    public string ActionGetAccounts => "Get Accounts";
    public string ActionGetDepartments => "Get Departments";
    public string ActionGetItemUnits => "Get Item Units";
    public string ActionGetReasons => "Get Inventory Adjustment Reasons";
    public QuickVirtualizedDropdown<BusinessAccountVM> AccountDropdown { get; set; } = default!;
    public QuickVirtualizedDropdown<LocationVM> LocationDropdown { get; set; } = default!;

    private BarcodeStore BarcodeStore = new();
    private List<ItemsVM> Items = new();

    async Task<(IEnumerable<SubsidiaryVM>, int)> SubsidiaryProvider(DataGridIntent intent)
    {
        return await subsidiaryHandler.GetSubsidiariesAsync(intent);
    }

    async Task<(IEnumerable<LocationVM>, int)> LocationProvider(DataGridIntent intent)
    {
        if (Model.Subsidiary is null) return ([], 0);

        return await locationHandler.GetLocationsBySubsidiaryAsync(intent, Model.Subsidiary.Id);
    }

    async Task<(IEnumerable<InventoryAdjustmentCategoryVM>, int)> CategoriesProvider(DataGridIntent intent)
    {
        return await adjustmentHandler.GetInventoryAdjustmentCategoriesAsync(intent);
    }
    async Task<(IEnumerable<BusinessAccountVM>, int)> AccountProvider(DataGridIntent intent)
    {
        if (Model.Reason is not null) return ([new BusinessAccountVM
        {
            Name = Model.Reason.AccountName,
            Id = Model.Reason.AccountId,
        }], 1);
        if (Model.Subsidiary is null) return ([], 0);
        return await accountHandler.GetBusinessAccountsBySubsidiaryDataGridAsync(intent, Model.Subsidiary.Id);
    }

    async Task<(IEnumerable<InventoryAdjustmentReasonVM>, int)> ReasonProvider(DataGridIntent intent)
    {
        return await adjustmentHandler.GetInventoryAdjustmentReasonsAsync(intent);
    }
    // bad naming. these are methods, not functions so they should be named something like ProvideDepartments or FetchDepartments
    // however, who cares
    async Task<(IEnumerable<DepartmentVM>, int)> DepartmentProvider(DataGridIntent intent)
    {
        return await departmentHandler.GetDepartmentsListAsync(intent);
    }

    async Task<(IEnumerable<ItemUnitVM>, int)> UnitsProvider(int itemid, DataGridIntent intent)
    {
        return await itemsHandler.GetItemUnits(itemid, intent);
    }

    async Task SetReason(InventoryAdjustmentReasonVM? reason)
    {
        Model.Reason = reason;
        if (reason != null)
        {
            Model.Account = new BusinessAccountVM
            {
                Name = reason.AccountName,
                Id = reason.AccountId
            };
        }

        await InvokeAsync(StateHasChanged);
    }

    public async Task SetSubsidiary(SubsidiaryVM? value)
    {
        Model.Subsidiary = value;
        LocationDropdown.Reset();
        AccountDropdown.Reset();
    }

    async Task AddItems(List<ItemsVM> items) {
        Model.Lines.AddRange(items.Select(x =>
            new InventoryAdjustmentLineVM
            {
                ItemId = x.Id,
                Type = Issue ? InventoryAdjustmentLineVM.Types.Issue : InventoryAdjustmentLineVM.Types.Receipt,
                ItemCode = x.ItemNumber,
                UsesBins = x.UsesBins,
                ItemDescription = x.Name,
                UoM = x.StockUnit,
                Location = Model.Location,
                QuantityOnHand = x.QuantityOnHand
            }
        ));
        await InvokeAsync(StateHasChanged);

        // Reload the table to display new items
        if (LinesTable?.DataGrid != null)
        {
            await LinesTable.DataGrid.Reload();
        }
    }

    Task DeleteLine(InventoryAdjustmentLineVM line) {
        Model.Lines.Remove(line);

        if (selectedItems.Any(x => x.ItemId == line.ItemId))
        {
            selectedItemIndex = -1;
            selectedItems.Clear();
        }

        LinesTable.DataGrid.Reload();

        return Task.CompletedTask;
    }

    async Task SecondaryActionClicked()
    {
        if (OnSecondaryActionClicked.HasDelegate) await OnSecondaryActionClicked.InvokeAsync(Model);
    }

    async Task ReturnClicked()
    {
        if (OnReturnClicked.HasDelegate) await OnReturnClicked.InvokeAsync(Model);
    }

    async Task LineSetUoM(InventoryAdjustmentLineVM line, ItemUnitVM? uom)
    {
        decimal oldcr = line.UoM?.ConversionRate ?? 1;
        decimal newcr = uom?.ConversionRate ?? 1;

        line.QuantityAlloted *= oldcr / newcr;
        line.UoM = uom;

        await InvokeAsync(StateHasChanged);
    }

    async Task LineSetLocation(InventoryAdjustmentLineVM line, LocationVM? location)
    {
        if (location is null)
        {
            line.Location = null;
            line.QuantityOnHand = 0;
            return;
        }

        var intent = new DataGridIntent
        {
            Filters = [DataGridFilterUtilities.Equal(nameof(ItemsVM.Id), line.ItemId)],
            Take = 1
        };
        var result = await itemsHandler.GetItemsAtLocationDataGridAsync(intent, location.Id);
        var item = result.Data.FirstOrDefault();
        line.Location = location;
        line.QuantityOnHand = item?.QuantityOnHand ?? 0;
    }

    async Task OnLocationChanged(LocationVM? value)
    {
        var originalValue = Model.Location;
        Model.Location = value;

        if (Model.Lines.Any())
        {
            var confirm = await DialogService.Confirm(message: "Changing the source warehouse may remove items that are no longer available") ?? false;
            if (!confirm)
            {
                await Task.Yield();
                Model.Location = originalValue;
                return;
            }
        }

        if (Model.Location is null) return;
        if (Model.Lines == null || Model.Lines.Count == 0) return;

        await SourceLocationItems();

        var itemsById = Items.ToDictionary(x => x.Id);

        foreach (var line in Model.Lines)
        {
            line.Location = Model.Location;
            line.QuantityOnHand = itemsById.TryGetValue(line.ItemId, out var item) ? item.QuantityOnHand : 0;
        }

        //Model.Lines.Clear();

        await InvokeAsync(StateHasChanged);
    }

    async Task<(IEnumerable<ItemsVM>, int)> SourceLocationItems()
    {
        var itemIds = Model.Lines.Select(x => x.ItemId).Distinct().ToList();

        DataGridIntent intent = new DataGridIntent
        {
            Filters = [DataGridFilterUtilities.In(nameof(ItemsVM.Id), itemIds)],

            Take = 1000
        };

        int location = Model.Location.Id;

        var result = location == 0 ?
        await itemsHandler.GetItemsDataGridAsync(intent) :
        await itemsHandler.GetItemsAtLocationDataGridAsync(intent, location);

        Items = result.Data.ToList();

        return result;
    }

    Task OnValidSubmit() => SubmitOnce.RunAsync(OnValidSubmitCore);

    async Task OnValidSubmitCore()
    {
        if (Model.Lines.Sum(x => x.QuantityAlloted) <= 0)
        {
            ToastService.Error("Please assign alloted quantities to items");
            return;
        } 

        if (!Model.Lines.Aggregate(true, (a, b) => a && b.IsAllAssignedToBins))
        {
            ToastService.Error("Please set inventory assignment details");
            return;
        } 
        if ( OnSubmit.HasDelegate)
        {
           await OnSubmit.InvokeAsync(Model);

        }
    }

    async void ApplyBarcodes()
    {
        if (!BarcodeStore.Any()) return;

        foreach (var barcode in BarcodeStore.Barcodes)
        {
            decimal baseItemCount = BarcodeStore.CountItemQuantityPerBarcode(barcode);
            if (baseItemCount == 0) continue;

            InventoryAdjustmentLineVM? itemLine;

            if (selectedItems.Any())
            {
                //itemLine = Model.Lines.FirstOrDefault(x => x.ItemId == selectedItems.First().ItemId && x.LineNumber == selectedItems.First().LineNumber);
                itemLine = Model.Lines[selectedItemIndex];
            }
            else
            {
                itemLine = Model.Lines.FirstOrDefault(x => x.ItemId == barcode.Item.Id);
            }

            if (itemLine != null)
            {
                // Convert base count to the line's specific UOM rate
                var lineConversionRate = itemLine.UoM?.ConversionRate ?? 1;
                itemLine.QuantityAlloted += baseItemCount / lineConversionRate;
            }
            else
            {
                var item = barcode.Item;

                // Default new lines to the item's StockUnit (Base UOM)
                var targetUom = barcode.UoM;
                var lineConversionRate = targetUom?.ConversionRate ?? 1;

                var newLine = new InventoryAdjustmentLineVM
                {
                    ItemId = item.Id,
                    Type = Issue ? InventoryAdjustmentLineVM.Types.Issue : InventoryAdjustmentLineVM.Types.Receipt,
                    ItemCode = item.ItemNumber,
                    UsesBins = item.UsesBins,
                    ItemDescription = item.Name,
                    UoM = targetUom,
                    Location = Model.Location,
                    QuantityAlloted = baseItemCount / lineConversionRate
                };
                if (Model.Location is not null)
                    await LineSetLocation(newLine, Model.Location);
                Model.Lines.Add(newLine);
            }
        }

        BarcodeStore.Clear();

        await InvokeAsync(StateHasChanged);

        // Reload the table to display new items
        if (LinesTable?.DataGrid != null)
        {
            await LinesTable.DataGrid.Reload();
        }
    }

    private IList<InventoryAdjustmentLineVM> selectedItems = new List<InventoryAdjustmentLineVM>();
    private int selectedItemIndex { get; set; } = -1;

    async Task OnRowClick(DataGridRowMouseEventArgs<InventoryAdjustmentLineVM> args)
    {
        if (selectedItems.Contains(args.Data))
        {
            selectedItems = new List<InventoryAdjustmentLineVM>();       // Unselect
            selectedItemIndex = -1;
        }
        else
        {
            selectedItems = new List<InventoryAdjustmentLineVM>();
            selectedItems = new List<InventoryAdjustmentLineVM> { args.Data }; // Select
            selectedItemIndex = Model.Lines.IndexOf(args.Data);
        }
    }

    bool IsValidBarcode(BarcodeVM barcode, out string reason)
    {
        var line = Model.Lines.FirstOrDefault(x => x.ItemId == barcode.Item?.Id && barcode.UoM?.Id == x.UoM?.Id && barcode.UoM is not null) ??
            Model.Lines.FirstOrDefault(x => x.ItemId == barcode.Item?.Id);

        if (selectedItems.Count != 0)
        {
            //line = selectedItems.FirstOrDefault(x => x.ItemId == barcode.Item?.Id);
            line = Model.Lines[selectedItemIndex];

            if (line.ItemId != barcode.Item?.Id)
            {
                reason = $"The item {barcode.Item?.ItemNumber} does not match the selected item {line.ItemCode}";
                return false;
            }
        }

        if (line is null)
        {
            reason = $"The item {barcode.Item?.ItemNumber} does not exist in the current document";
            return false;
        }

        var uomRate = line.UoM?.ConversionRate ?? 1;
        var itemCount = BarcodeStore.CountItemQuantity(line.ItemId) / uomRate;
        var incomingCount = (barcode.UoM?.ConversionRate ?? 0) / uomRate;

        if (Issue && line.QuantityOnHandByUoM - line.QuantityAlloted - itemCount < incomingCount)
        {
            reason = $"The quantity of the item {line.ItemCode} exceeds the expected amount";
            return false;
        }

        reason = "";
        return true;
    }
}
