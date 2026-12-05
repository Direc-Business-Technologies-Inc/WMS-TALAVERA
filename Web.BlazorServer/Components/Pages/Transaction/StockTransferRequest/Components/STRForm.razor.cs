using Application.DataTransferObjects.Transactions.StockTransferRequest;
using Domain.Entities.ValueObjects.Others;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Radzen;
using Shared.Entities;
using Shared.Libraries.Utilities;
using Web.BlazorServer.Components.Custom;
using Web.BlazorServer.Components.Base;
using Web.BlazorServer.Components.Pages.Transaction.Others.BarcodeScanning;
using Web.BlazorServer.Components.Shared.Abstraction;
using Web.BlazorServer.Components.Shared.Others;
using Web.BlazorServer.Handlers.Repositories.Administration.User;
using Web.BlazorServer.Handlers.Repositories.Others;
using Web.BlazorServer.Handlers.Repositories.Transaction.StockTransferRequest;
using Web.BlazorServer.Helpers;
using Web.BlazorServer.Services.Repositories;
using Web.BlazorServer.ViewModels.Others;
using Web.BlazorServer.ViewModels.Transaction.Receiving;
using Web.BlazorServer.ViewModels.Transaction.StockTransferRequest;

namespace Web.BlazorServer.Components.Pages.Transaction.StockTransferRequest.Components;

public partial class STRForm
{
    SubmitOnce SubmitOnce { get; } = new();
    bool IsSubmitGuardActive => SubmitOnce.IsSubmitting;
    [Parameter][EditorRequired] public StockTransferRequestInfoVM Model { get; set; } = new();
    [Parameter] public Func<StockTransferRequestInfoVM, Task<bool>>? OnSubmit { get; set; }
    [Parameter] public EditContext? EditContext { get; set; }
    [Parameter] public bool ReadOnly { get; set; } = false;
    [Parameter] public bool LoadSubsidiary { get; set; } = true;
    [Parameter] public bool IsBusy { get; set; } = false;
    [Parameter] public string? ReturnURI { get; set; }
    [Parameter] public string? ActionURI { get; set; }
    [Parameter] public string ActionLabel { get; set; } = "Submit";
    [Parameter] public string ReturnLabel { get; set; } = "Return";
    [Parameter] public bool EditMode { get; set; } = false;

    [Inject] IGridSettingsService GridSettingsService { get; set; } = default!;
    [Inject] ILocationHandler LocationHandler { get; set; } = default!;
    [Inject] ISubsidiaryHandler SubsidiaryHandler { get; set; } = default!;
    [Inject] IStockTransferRequestHandler StockTransferRequestHandler { get; set; } = default!;
    [Inject] IVendorHandler VendorHandler { get; set; } = default!;
    [Inject] IItemsHandler ItemsHandler { get; set; } = default!;
    [Inject] IHttpContextAccessor httpContextAccessor { get; set; } = default!;
    [Inject] IUserManagementHandler UserManagementHandler { get; set; } = default!;

    AppTable<StockTransferRequestLineVM> LinesTable = default!;
    DataGridSettings TableSettings { get; set; } = new();

    readonly string ActionGetLocations = "Get Locations";
    readonly string ActionGetSubsidiaries = "Get Subsidiaries";
    readonly string ActionGetVendors = "Get Vendors";
    readonly string ActionGetItemUnits = "Get Item Units";
    readonly string ActionGetEmployees = "Get Employees";

    private QuickVirtualizedDropdown<LocationVM>? SourceLocationDropdown { get; set; }
    private QuickVirtualizedDropdown<LocationVM>? DestinationLocationDropdown { get; set; }
    private QuickVirtualizedDropdown<VendorVM>? VendorDropdown { get; set; }
    QuickVirtualizedDropdown<PurchaseSubcategoryVM> PurchaseSubcategoryDropdown { get; set; } = default!;


    private List<TransferCategory> ReturnCategories = [.. TransferCategory.ReturnCategories];

    private List<ItemsVM> Items = new();

    private BarcodeStore BarcodeStore = new();

    bool DefaultSubsidiaryLoading = false;

    public string ReferenceString => string.IsNullOrEmpty(Model.ReferenceNumber) ?
        ReadOnly ? "N/A" : "Auto-Generated" :
        Model.ReferenceNumber;
    public string StatusString => Model.Status is null ?
        ReadOnly ? "N/A" : "To be submitted" :
        string.IsNullOrEmpty(Model.Status.Name) ? "---" : Model.Status.Name;
    public bool IsSubmitting = false;
    public bool Disabled => IsBusy || IsSubmitting;
    bool HasPurchaseClassification => PurchaseClassificationItemRules.IsSelected(Model.PurchaseCategory, Model.PurchaseSubcategory);
    bool CanEnterItems => HasPurchaseClassification && Model.SourceLocation is not null;

    bool EnsureItemEntrySelections()
    {
        if (CanEnterItems) return true;
        ToastService.Error("Select a Purchase Category, Purchase Subcategory, and source location before adding or scanning items.", "Missing Selection");
        return false;
    }

    bool MatchesPurchaseClassification(ItemsVM? item) =>
        PurchaseClassificationItemRules.Matches(item, Model.PurchaseCategory, Model.PurchaseSubcategory);

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);
        if (firstRender)
        {
            await LoadGridSettings();
        }
    }

    async Task LoadGridSettings()
    {
        if (GridSettingsLoaded) return;

        await GridSettingsService.SetGridSettings(LinesTable.DataGrid, settings => TableSettings = settings ?? new());
        GridSettingsLoaded = true;

        await LinesTable.DataGrid.ReloadSettings();
        await LinesTable.DataGrid.Reload();
    }

    Task HandleSubmit() => SubmitOnce.RunAsync(HandleSubmitCore);

    async Task HandleSubmitCore()
    {
        if (!EnsureItemEntrySelections()) return;
        if (Model.Lines.Count == 0)
        {
            ToastService.Error("Please add at least one item");
            return;
        }

        if (Model.Lines.Any(x => x.QuantityAlloted > x.QuantityAvailableByUoM))
        {
            ToastService.Error("Some alloted items exceed the available quantity", "Error");
            return;
        }

        if (!await PurchaseClassificationItemRules.ValidateItemsAsync(ItemsHandler,
            Model.Lines.Select(line => line.ItemId), Model.PurchaseCategory, Model.PurchaseSubcategory))
        {
            ToastService.Error("Some items do not match the selected Purchase Category and Purchase Subcategory. Remove them and select matching items.", "Invalid Item");
            return;
        }

        // Per-line Preferred Vendor is required on every line of every category
        // (posted to custcol_dbti_vendor). Name the offending lines so the user
        // can find them; per-row RadzenRequiredValidator cannot work here because
        // grid rows share one column template.
        var linesMissingVendor = Model.Lines
            .Select((line, index) => (line, index))
            .Where(x => x.line.Vendor is null)
            .Select(x => (x.line.LineNumber ?? x.index + 1).ToString())
            .ToList();
        if (linesMissingVendor.Count > 0)
        {
            ToastService.Error($"Preferred Vendor is required on line(s): {string.Join(", ", linesMissingVendor)}", "Error");
            return;
        }

        if (Model.RequestedBy is null)
        {
            ToastService.Error("Please select a Requested By employee", "Error");
            return;
        }

        // Return categories no longer require a header Preferred Vendor; the
        // per-line check above is the vendor capture requirement.

        bool success = true;
        if (OnSubmit is not null) success = await OnSubmit(Model);
        if (success && !string.IsNullOrEmpty(ActionURI))
        {
            NavManager.NavigateTo(ActionURI, true);
        }
    }

    async Task AddItems(List<ItemsVM> items)
    {
        if (!EnsureItemEntrySelections()) return;
        if (items.Any(item => !MatchesPurchaseClassification(item)))
        {
            ToastService.Error("Some selected items do not match the selected Purchase Category and Purchase Subcategory.", "Invalid Item");
            return;
        }
        foreach (var item in items)
        {
            Model.Lines.Add(new()
            {
                ItemId = item.Id,
                ItemCode = item.ItemNumber,
                ItemDescription = item.Name,
                Warehouse = Model.SourceLocation?.Name ?? string.Empty,
                PreferredBin = item.PreferredBin,
                UoM = item.PurchaseUnit,
                Vendor = item.PreferredVendorId.HasValue ? new VendorVM { Id = item.PreferredVendorId.Value, Name = item.PreferredVendorName ?? string.Empty } : null,
                QuantityOnHand = item.QuantityOnHand,
                QuantityAvailable = item.QuantityAvailable,
                QuantityAlloted = 0
            });
        }
        await InvokeAsync(StateHasChanged);

        // Reload the table to display new items
        if (LinesTable?.DataGrid != null)
        {
            await LinesTable.DataGrid.Reload();
        }
    }

    async Task<(IEnumerable<LocationVM>, int)> SourceLocationProvider(DataGridIntent intent)
    {
        if (Model.Subsidiary is null) return ([], 0);

        var result = await LocationHandler.GetLocationsBySubsidiaryAsync(intent, Model.Subsidiary.Id);

        return result;
    }

    async Task<(IEnumerable<ItemsVM>, int)> SourceLocationItems(bool includeUnavailable = false)
    {
        var itemIds = Model.Lines.Select(x => x.ItemId).Distinct().ToList();

        DataGridIntent intent = new DataGridIntent
        {
            Filters = [DataGridFilterUtilities.In(nameof(ItemsVM.Id), itemIds)],

            Take = 1000
        };

        if (!includeUnavailable)
        {
            intent.Filters.Insert(0, DataGridFilterUtilities.GreaterThan(nameof(ItemsVM.QuantityAvailable), 0));
        }

        int location = Model.SourceLocation.Id;

        var result = location == 0 ?
        await ItemsHandler.GetItemsDataGridAsync(intent) :
        await ItemsHandler.GetItemsAtLocationDataGridAsync(intent, location, VendorSubsidiary?.Id ?? Model.Subsidiary?.Id);

        Items = result.Data.ToList();

        return result;
    }

    async Task<(IEnumerable<LocationVM>, int)> DestinationLocationProvider(DataGridIntent intent)
    {
        if (Model.ToSubsidiary is null) return ([], 0);

        if (Model.IsIntercompany)
        {
            return await LocationHandler.GetLocationsBySubsidiaryAsync(
                intent,
                Model.ToSubsidiary.Id);
        }

        return await LocationHandler.GetLocationsBySubsidiaryAsync(
                intent,
                Model.Subsidiary.Id);
    }

    /// <summary>
    ///     Owning subsidiary for Preferred Vendor. Intercompany documents scope the
    ///     vendor to the To Subsidiary, everything else to the source Subsidiary.
    ///     Single-sourced so the dropdown and the reset-on-subsidiary-change check
    ///     can never disagree.
    /// </summary>
    private SubsidiaryVM? VendorSubsidiary =>
        Model.IsIntercompany && Model.ToSubsidiary is not null ? Model.ToSubsidiary : Model.Subsidiary;

    async Task<(IEnumerable<VendorVM>, int)> VendorProvider(DataGridIntent intent)
    {
        // Preferred Vendor is a header-level concept on the transfer order
        // (custbody_dbti_return_to_vendor), scoped to the owning subsidiary.
        // Previously this keyed off ToSubsidiary alone, which returned an empty
        // list for every non-intercompany document and left the dropdown unusable.
        var subsidiary = VendorSubsidiary;

        if (subsidiary is null) return ([], 0);

        return await VendorHandler.GetTradeVendorsListBySubsidiaryAsync(intent, subsidiary.Id);
    }

    async Task<(IEnumerable<SubsidiaryVM>, int)> SubsidiaryProvider(DataGridIntent intent)
    {
        var result = await SubsidiaryHandler.GetSubsidiariesAsync(intent);

        return result;
    }

    async Task<(IEnumerable<SubsidiaryVM>, int)> ToSubsidiaryProvider(DataGridIntent intent)
    {
        var result = await SubsidiaryHandler.GetSubsidiariesAsync(intent);

        return result;
    }

    async Task<(IEnumerable<EmployeeNsVM>, int)> EmployeeProvider(DataGridIntent intent)
    {
        return await UserManagementHandler.GetAllEmployeesAsync(intent);
    }

    async Task<(IEnumerable<PurchaseCategoryVM>, int)> PurchaseCategoryProvider(DataGridIntent intent)
    {
        var result = await SubsidiaryHandler.GetPurchaseCategoriesAsync(intent);

        return result;
    }

    async Task<(IEnumerable<PurchaseSubcategoryVM>, int)> PurchaseSubcategoryProvider(DataGridIntent intent)
    {
        if (Model.PurchaseCategory is null) return ([], 0);
        var result = await SubsidiaryHandler.GetPurchaseSubCategoriesAsync(Model.PurchaseCategory, intent);

        return result;
    }

    async Task PurchaseCategorySet(PurchaseCategoryVM? val)
    {
        if (Model.PurchaseCategory?.Id == val?.Id) return;
        if (!await ClearItemsForClassificationChange()) return;
        Model.PurchaseCategory = val;
        Model.PurchaseSubcategory = null;

        PurchaseSubcategoryDropdown.Reset();
    }

    async Task PurchaseSubcategorySet(PurchaseSubcategoryVM? val)
    {
        if (Model.PurchaseSubcategory?.Id == val?.Id) return;
        if (!await ClearItemsForClassificationChange()) return;
        Model.PurchaseSubcategory = val;
    }

    async Task<bool> ClearItemsForClassificationChange()
    {
        if ((Model.Lines.Any() || BarcodeStore.Any()) &&
            await DialogService.Confirm("Changing purchase classification will clear added items and scanned barcodes. Continue?") != true)
            return false;

        Model.Lines.Clear();
        BarcodeStore.Clear();
        selectedItems.Clear();
        selectedItemIndex = -1;
        if (LinesTable?.DataGrid is not null) await LinesTable.DataGrid.Reload();
        return true;
    }

    async Task<(IEnumerable<ItemUnitVM>, int)> ItemUnitProvider(int itemId, DataGridIntent intent, CancellationToken ct = default)
    {
        var result = await ItemsHandler.GetItemUnits(itemId, intent, ct);

        return result;
    }

    public async Task OnSubsidiaryChanged(SubsidiaryVM? value)
    {
        var originalValue = Model.Subsidiary;
        Model.Subsidiary = value;

        if (Model.Lines.Any())
        {
            var confirm = await DialogService.Confirm(message: "Changing subsidiaries will clear added items") ?? false;
            if (!confirm)
            {
                await Task.Yield();
                Model.Subsidiary = originalValue;
                return;
            }
        }

        Model.Lines.Clear();
        BarcodeStore.Clear();

        await OnLocationChanged(null);
        if (!Model.IsIntercompany)
        {
            await OnToSubsidiaryChanged(value);
        }
        SourceLocationDropdown?.Reset();
        await InvokeAsync(StateHasChanged);
    }


    async Task OnLocationChanged(LocationVM? value)
    {
        var originalValue = Model.SourceLocation;
        Model.SourceLocation = value;

        if (Model.Lines.Any())
        {
            var confirm = await DialogService.Confirm(message: "Changing the source warehouse may remove items that are no longer available") ?? false;
            if (!confirm)
            {
                await Task.Yield();
                Model.SourceLocation = originalValue;
                return;
            }
        }

        if (IsSameLocation(Model.SourceLocation, Model.DestinationLocation))
        {
            ToastService.Error("Source location may not be the same as the destination location");
            await Task.Yield();
            Model.SourceLocation = originalValue;
            return;
        }

        if (originalValue?.Id != value?.Id) BarcodeStore.Clear();

        if (Model.SourceLocation is null) return;
        if (Model.Lines == null || Model.Lines.Count == 0) return;

        await SourceLocationItems();

        var itemsById = Items.ToDictionary(x => x.Id);

        Model.Lines.RemoveAll(line => !itemsById.ContainsKey(line.ItemId));

        foreach (var line in Model.Lines)
        {
            var item = itemsById[line.ItemId];

            line.Warehouse = Model.SourceLocation?.Name ?? string.Empty;
            line.PreferredBin = item.PreferredBin;
            line.QuantityOnHand = item.QuantityOnHand;
            line.QuantityAvailable = item.QuantityAvailable;
        }

        //Model.Lines.Clear();

        await InvokeAsync(StateHasChanged);
    }

    async Task OnDestinationLocationChanged(LocationVM? value)
    {
        var originalValue = Model.DestinationLocation;
        Model.DestinationLocation = value;

        if (IsSameLocation(Model.SourceLocation, Model.DestinationLocation))
        {
            ToastService.Error("Destination location may not be the same as the source location");
            await Task.Yield();
            Model.DestinationLocation = originalValue;
        }

        await InvokeAsync(StateHasChanged);
    }

    bool IsSameLocation(LocationVM? a, LocationVM? b)
    {
        return a is null || b is null ? false : a.Id == b.Id;
    }

    private IList<StockTransferRequestLineVM> selectedItems = new List<StockTransferRequestLineVM>();
    private int selectedItemIndex { get; set; } = -1;

    async Task OnRowClick(DataGridRowMouseEventArgs<StockTransferRequestLineVM> args)
    {
        if (selectedItems.Contains(args.Data))
        {
            selectedItems = new List<StockTransferRequestLineVM>();       // Unselect
            selectedItemIndex = -1;
        }
        else
        {
            selectedItems = new List<StockTransferRequestLineVM>();
            selectedItems = new List<StockTransferRequestLineVM> { args.Data }; // Select
            selectedItemIndex = Model.Lines.IndexOf(args.Data);
        }
    }

    bool IsValidBarcode(BarcodeVM barcode, out string reason)
    {
        if (!CanEnterItems || !MatchesPurchaseClassification(barcode.Item))
        {
            reason = "The scanned item must match the selected Purchase Category and Purchase Subcategory.";
            return false;
        }
        var line = Model.Lines.FirstOrDefault(x => x.ItemId == barcode.Item?.Id);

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

        var itemId = barcode.Item!.Id;
        var allocatedBaseQuantity = Model.Lines.Where(existing => existing.ItemId == itemId)
            .Sum(existing => existing.QuantityAlloted * (existing.UoM?.ConversionRate ?? 1));
        var incomingBaseQuantity = barcode.UoM?.ConversionRate ?? 0;
        var available = line?.QuantityAvailable ?? barcode.Item.QuantityAvailable;
        if (available <= 0 || allocatedBaseQuantity + BarcodeStore.CountItemQuantity(itemId) + incomingBaseQuantity > available)
        {
            reason = $"The scan would exceed available quantity for item {barcode.Item.ItemNumber}.";
            return false;
        }

        reason = "";
        return true;
    }

    decimal GetLineQuantity(StockTransferRequestLineVM line)
    {
        decimal itemCount = BarcodeStore.CountItemQuantity(line.ItemId) / (line.UoM?.ConversionRate ?? 1);

        return line.QuantityAlloted + itemCount;
    }

    void SetLineQuantity(StockTransferRequestLineVM line, decimal amount)
    {
        decimal itemCount = BarcodeStore.CountItemQuantity(line.ItemId) / (line.UoM?.ConversionRate ?? 1);

        decimal diff = Math.Max(amount, itemCount);

        line.QuantityAlloted = diff - itemCount;
    }

    async Task ApplyBarcodes()
    {
        if (!BarcodeStore.Any()) return;
        if (!EnsureItemEntrySelections()) return;
        if (BarcodeStore.Barcodes.Any(barcode => !MatchesPurchaseClassification(barcode.Item)))
        {
            ToastService.Error("Scanned items must match the selected Purchase Category and Purchase Subcategory.", "Invalid Item");
            BarcodeStore.Clear();
            return;
        }

        foreach (var barcode in BarcodeStore.Barcodes)
        {
            decimal baseItemCount = BarcodeStore.CountItemQuantityPerBarcode(barcode);
            if (baseItemCount == 0) continue;

            StockTransferRequestLineVM? itemLine;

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

                Model.Lines.Add(new StockTransferRequestLineVM
                {
                    ItemId = item.Id,
                    ItemCode = item.ItemNumber,
                    ItemDescription = item.Name,
                    Warehouse = Model.SourceLocation?.Name ?? string.Empty,
                    PreferredBin = item.PreferredBin,
                    UoM = targetUom,
                    Vendor = item.PreferredVendorId.HasValue ? new VendorVM { Id = item.PreferredVendorId.Value, Name = item.PreferredVendorName ?? string.Empty } : null,
                    QuantityOnHand = item.QuantityOnHand,
                    QuantityAvailable = item.QuantityAvailable,
                    QuantityAlloted = baseItemCount / lineConversionRate
                });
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

    public async Task OnToSubsidiaryChanged(SubsidiaryVM? value)
    {
        if (Model.ToSubsidiary?.Id != value?.Id) BarcodeStore.Clear();
        Model.ToSubsidiary = value;

        Model.DestinationLocation = null;
        DestinationLocationDropdown?.Reset();

        // Header + line Preferred Vendors are scoped to the owning subsidiary, so
        // they MUST be cleared when either subsidiary changes - otherwise a vendor
        // from the previous subsidiary would be posted to NetSuite against the new one.
        if (Model.Vendor is not null)
        {
            Model.Vendor = null;
            VendorDropdown?.Reset();
        }
        foreach (var line in Model.Lines)
        {
            line.Vendor = null;
        }
    }

    async Task SubmitForApproval()
    {
        IsSubmitting = true;
        await InvokeAsync(StateHasChanged);

        var action = await AppActionFactory.RunConfirmedAsync(async () =>
        {
            await StockTransferRequestHandler.SubmitStockTransferRequestForApproval(Model);
        }, "Submit Stock Transfer Request for Approval");

        action.OnSuccess(() =>
        {
            NavManager.NavigateTo(NavManager.Uri, true);
            return Task.CompletedTask;
        });

        action.OnFailure((ex) =>
        {
            if (ex is null) return Task.CompletedTask;

            ToastService.Error(ex.Message);
            return Task.CompletedTask;
        });

        IsSubmitting = false;
        await InvokeAsync(StateHasChanged);
    }

    async Task DeleteLine(StockTransferRequestLineVM line)
    {
        Model.Lines.Remove(line);
        if (selectedItems.Any(x => x.ItemId == line.ItemId))
        {
            selectedItemIndex = -1;
            selectedItems.Clear();
        }
        await LinesTable.DataGrid.Reload();
    }

    async Task SetLineUoM(StockTransferRequestLineVM line, ItemUnitVM? uom)
    {
        decimal oldcr = line.UoM?.ConversionRate ?? 1;
        decimal newcr = uom?.ConversionRate ?? 1;

        line.QuantityAlloted *= oldcr / newcr;

        line.UoM = uom;
    }

    async Task LineVendorSet(StockTransferRequestLineVM line, VendorVM? vendor)
    {
        line.Vendor = vendor;
        await InvokeAsync(StateHasChanged);
    }

    // Transfer Order and Intercompany Transfer Order resolve to the same printout scriptlet,
// so a single builder covers both. Previously this branched on IsInterCompany between two
// byte-identical constants.
string? PrintableURL => NetSuitePrint.TransferOrder(Model.Id);

    void Return()
    {
        if (!string.IsNullOrEmpty(ReturnURI)) NavManager.NavigateTo(ReturnURI, true);
    }

    void ActionClicked()
    {
        if (ReadOnly && !string.IsNullOrEmpty(ActionURI)) NavManager.NavigateTo(ActionURI, true);
    }
}
