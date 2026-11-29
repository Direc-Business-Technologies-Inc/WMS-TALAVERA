using Microsoft.JSInterop;
using Mobile.MAUI.Services;
using Mobile.MAUI.ViewModel;
using Shared.Libraries.ViewModel;
using Shared.Libraries.ViewModel.Returns;
using static Mobile.MAUI.MauiProgram;
using AppAction = Mobile.MAUI.Services.AppAction;
using static Mobile.MAUI.Helpers.FormatHelper;
using Mobile.MAUI.Components.Reusables;

namespace Mobile.MAUI.Components.Pages.Packing.Returns;

public partial class ReturnsItemView : IAsyncDisposable
{
    [Parameter]
    public string OrderNumber { get; set; }
    AppAction<List<ReturnsLineVM>> ActionGetReturnsItems { get; set; }
    AppAction ActionUpdateStartTime { get; set; }
    AppAction<bool> ActionSaveScan { get; set; }
    private readonly Mobile.MAUI.Helpers.PackingSessionGate _session = new();

    List<ReturnsLineVM> ReturnsItems = [];
    List<ReturnsLineVM> FilteredReturnsItems = [];
    List<ReturnsLineVM> ScansNeedingReview = [];
    ReturnsLineVM? LastScanned;

    ReturnsLineVM? SelectedLine;
    //ReturnsLineVM? LastScanned => ReturnsItems.OrderByDescending(x => x.ScanCount).FirstOrDefault();

    int ActiveTabIndex { get; set; } = 0;
    private int _scanCount;
    int ScanCount
    {
        get => _scanCount;
        set
        {
            _scanCount = value;
            if (value > 0) MarkScansDirty();
        }
    }
    bool SaveBtnDisabled => ScanCount == 0;
    //bool IsWeightDialogOpen = false;
    //decimal? ChangeWeight = null;

    private string SearchText { get; set; } = string.Empty;

    // Backorder notification
    bool HasBackorderItems
    {
        get
        {
            return ReturnsItems.Any(x => x.LineQuantityBackOrdered > 0);
        }
    }

    protected override async Task OnInitializedAsync()
    {
        ActionGetReturnsItems = new AppAction<List<ReturnsLineVM>>
        {
            Name = "GetReturnsItems",
            TaskAsync = async () =>
            {
                await InvokeAsync(StateHasChanged);
                var res = await Client.Post<List<ReturnsLineVM>>("/Packing/Returns/Items", new { OrderNumber = OrderNumber });
                return res;
            },
            OnSuccess = async (result) =>
            {
                ReturnsItems = (result.Data ?? []).Select(line => new ReturnsLineVM
                {
                    NetsuiteOrderInternalId = line.NetsuiteOrderInternalId,
                    OrderNumber = line.OrderNumber,
                    OrderType = line.OrderType,
                    OrderStatus = line.OrderStatus,
                    TransferCategory = line.TransferCategory,

                    NetsuiteFromLocationInternalId = line.NetsuiteFromLocationInternalId,
                    NetsuiteToLocationInternalId = line.NetsuiteToLocationInternalId,

                    NetsuiteFromSubsidiaryInternalId = line.NetsuiteFromSubsidiaryInternalId,
                    NetsuiteSubsidiaryDefaultBOInternalId = line.NetsuiteSubsidiaryDefaultBOInternalId,
                    NetsuiteToSubsidiaryInternalId = line.NetsuiteToSubsidiaryInternalId,

                    LocationName = line.LocationName,
                    LocationUsedBin = line.LocationUsedBin,

                    LineSequenceNumber = line.LineSequenceNumber,
                    TransactionLineType = line.TransactionLineType,

                    NetsuiteMaterialInternalId = line.NetsuiteMaterialInternalId,
                    MaterialCode = line.MaterialCode,
                    MaterialName = line.MaterialName,
                    MaterialWeight = line.MaterialWeight,

                    NetsuiteMaterialPrefferedBinId = line.NetsuiteMaterialPrefferedBinId,
                    PreferredBinQuantityAvailableGood = line.PreferredBinQuantityAvailableGood,
                    PreferredBinQuantityAvailableBad = line.PreferredBinQuantityAvailableBad,

                    NetsuiteMaterialVendorAssignedBin = line.NetsuiteMaterialVendorAssignedBin,
                    VendorAssignedBinQuantityAvailableGood = line.VendorAssignedBinQuantityAvailableGood,
                    VendorAssignedBinQuantityAvailableBad = line.VendorAssignedBinQuantityAvailableBad,

                    LocationItemQuantityAvailable = line.LocationItemQuantityAvailable,

                    LocationItemQuantityAvailableGood = line.LocationItemQuantityAvailableGood,
                    LocationItemQuantityAvailableBad = line.LocationItemQuantityAvailableBad,

                    LineQuantity = line.LineQuantity,
                    LineQuantityCommitted = line.LineQuantityCommitted,
                    LineQuantityPacked = line.LineQuantityPacked,
                    LineQuantityBackOrdered = line.LineQuantityBackOrdered,

                    NetsuiteUoMInternalId = line.NetsuiteUoMInternalId,
                    UoMName = line.UoMName,
                    UoMRate = line.UoMRate,

                    ScanCount = 0,
                    ScannedQuantity = 0,
                    ScannedWeight = 0,
                    IsBad = false,
                }).ToList() ?? [];

                ApplySearch();
                await InvokeAsync(StateHasChanged);
            },
        };

        ActionSaveScan = new AppAction<bool>
        {
            Name = "SaveReturnsScan",
            TaskAsync = async () =>
            {
                if (ScansNeedingReview.Count > 0)
                    throw new InvalidOperationException("Scanned Returns lines are no longer available. Review the missing scans before saving; reload the order to start a new scan session.");

                var snapshot = PrepareSaveSnapshot();
                await InvokeAsync(StateHasChanged);
                var res = await Client.Post<bool>("/Packing/Returns/SaveScan", snapshot);
                return res;
            },
            OnSuccess = async (result) =>
            {
                if (!result.Success)
                {
                    await Toast.Error(result.ErrorMessage);
                    return;
                }

                MarkScansClean();
                await Toast.Success("Scanned items saved sucessfully");
                NavManager.NavigateTo("/packing");
            }
        };

        BroadcastService.BroadcastReceived += HandleItemScan;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            await ActionFactory.ExecuteAppActionAsync(ActionGetReturnsItems);
        }
    }

    async Task LoadReturns()
    {
        await ActionFactory.ExecuteAppActionAsync(ActionGetReturnsItems);
    }

    #region Search
    private async Task OnSearchInput(ChangeEventArgs args)
    {
        SearchText = args.Value?.ToString() ?? string.Empty;

        ApplySearch();

        await InvokeAsync(StateHasChanged);
    }

    private async Task ClearSearch()
    {
        SearchText = string.Empty;

        ApplySearch();

        await InvokeAsync(StateHasChanged);
    }

    private void ApplySearch()
    {
        if (string.IsNullOrWhiteSpace(SearchText))
        {
            FilteredReturnsItems = ReturnsItems.ToList();
            return;
        }

        var search = SearchText.Trim();

        FilteredReturnsItems = ReturnsItems
            .Where(row => MatchesSearch(row, search))
            .ToList();
    }

    private static bool MatchesSearch(ReturnsLineVM row, string search)
    {
        if (ContainsIgnoreCase(row.MaterialCode, search))
            return true;

        if (ContainsIgnoreCase(row.MaterialName, search))
            return true;

        if (ContainsIgnoreCase(row.LocationName, search))
            return true;

        if (ContainsIgnoreCase(row.UoMName, search))
            return true;

        return false;
    }

    private static bool ContainsIgnoreCase(string? source, string search)
    {
        return !string.IsNullOrWhiteSpace(source) &&
               source.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    #endregion

    private async Task SelectLine(ReturnsLineVM item)
    {
        using var edit = _session.TryBeginEdit();
        if (edit is null) return;

        if (ManualEntry)
        {
            if (!IsValidForManualEntry(item))
            {
                await Toast.Warning("Scan the same SKU 11 times before using Manual Entry.");
                return;
            }

            try
            {
                var result = await Dialog.OpenAsync<ManualEntryDialog>(
                    "Manual Entry",
                    new Dictionary<string, object>
                    {
                        { "ItemName", item.MaterialName },
                        { "PlannedQty", item.NSLineQuantityReceived },
                        { "GoodQty", item.ScannedQuantity },
                        { "ShowBad", 1},
                        { "ShowMissing", 0}
                    },
                    new DialogOptions
                    {
                        ShowClose = true,
                    });

                if (result is ManualEntryDialog.ManualEntryResult entry)
                {
                    ScanCount = 1;
                    item.ScannedQuantity = entry.GoodQty;
                }
            }
            finally
            {
            }
        }

        if (SelectedLine?.LineSequenceNumber == item.LineSequenceNumber)
        {
            SelectedLine = null;
        }
        else
        {
            SelectedLine = item;
        }

        InvokeAsync(StateHasChanged);
    }

    private bool IsSelected(ReturnsLineVM row)
    {
        return SelectedLine?.LineSequenceNumber == row.LineSequenceNumber;
    }

    async void HandleItemScan(object sender, string message)
    {
        try
        {
            await InvokeAsync(() => ProcessItemScan(message));
        }
        catch (Exception e)
        {
            await Toast.Error(e.Message);
        }
    }

    private async Task ProcessItemScan(string message)
    {
        using var edit = _session.TryBeginEdit();
        if (edit is null)
        {
            await Toast.Warning("Scan not accepted while saving or refreshing. Wait, then scan again.");
            return;
        }

        try
        {
            var scanned = message?.Trim();

            if (string.IsNullOrWhiteSpace(scanned))
                return;

            if (NegateQuantity)
            {
                await NegateScannedItem(scanned);
                return;
            }

            var resolution = await BarcodeResolver.ResolveAsync(scanned);

            if (!resolution.IsFound)
            {
                if (resolution.IsFailure)
                {
                    await Toast.Error(resolution.Message);
                }
                else
                {
                    await Toast.Warning(resolution.Message);
                }

                return;
            }

            var barcode = resolution.Barcode!;

            var line = ReturnsItems.FirstOrDefault(x =>
                    x.NetsuiteMaterialInternalId == barcode.NetsuiteMaterialInternalId &&
                    (SelectedLine == null ||
                     x.LineSequenceNumber == SelectedLine.LineSequenceNumber));

            if (line is null)
            {
                await Toast.Warning("Item not found in this Returns.");
                return;
            }

            var isOverScan = line.ScannedQuantity >= line.NSLineQuantityPacked;

            if (isOverScan)
            {
                await Toast.Warning($"Over-scanning item: {line.MaterialCode}.");
                return;
            }

            var scanQty = barcode.UoMRate / line.UoMRate;

            var remainingQty = line.NSLineQuantityPacked - line.ScannedQuantity;

            bool isExceed = scanQty > remainingQty;

            if (isExceed)
            {
                await Toast.Warning($"Scan quantity exceeds remaining quantity for item: {line.MaterialCode}.");
                return;
            }

            //decimal? weight = null;

            //if (ChangeWeight.HasValue)
            //{
            //    weight = ChangeWeight;
            //}
            //else if (!barcode.DefaultWeight.HasValue)
            //{
            //    if (IsWeightDialogOpen)
            //    {
            //        return;
            //    }

            //    weight = await GetWeightAsync(barcode.MaterialName, barcode.UoMName);

            //    if (!weight.HasValue || weight.Value == 0m)
            //    {
            //        await Toast.Warning("Scan cancelled - no weight entered");
            //        return;
            //    }

            //    barcode.DefaultWeight = weight;
            //}
            //else
            //{
            //    weight = barcode.DefaultWeight;
            //}

            line.ScannedQuantity += barcode.UoMRate / line.UoMRate;
            //line.ScannedWeight += weight ?? 0m;
            line.ScanCount++;

            LastScanned = line;

            ScanCount++;
            await RevealLastScanned();
            //ChangeWeight = null; // reset the ChangeWeight after each scan

            await InvokeAsync(StateHasChanged);
        }
        catch (Exception e)
        {
            await Toast.Error(e.Message);
        }
    }

    async Task NegateScannedItem(string scanned)
    {
        try
        {
            var resolution = await BarcodeResolver.ResolveAsync(scanned);

            if (!resolution.IsFound)
            {
                if (resolution.IsFailure)
                {
                    await Toast.Error(resolution.Message);
                }
                else
                {
                    await Toast.Warning(resolution.Message);
                }

                return;
            }

            var barcode = resolution.Barcode!;

            var line = ReturnsItems.FirstOrDefault(x =>
                    x.NetsuiteMaterialInternalId == barcode.NetsuiteMaterialInternalId &&
                    (SelectedLine == null ||
                     x.LineSequenceNumber == SelectedLine.LineSequenceNumber));

            if (line is null)
            {
                await Toast.Warning("Item not found in this Returns.");
                return;
            }

            var scanQty = barcode.UoMRate / line.UoMRate;

            bool isExceed = scanQty > line.ScannedQuantity;

            if (isExceed)
            {
                await Toast.Warning($"Scan quantity exceeds remaining quantity for item: {line.MaterialCode}.");
                return;
            }

            //decimal? weight = null;

            //weight = await GetWeightAsync(barcode.MaterialName, barcode.UoMName);

            //if (!weight.HasValue || weight.Value == 0m)
            //{
            //    await Toast.Warning("Scan cancelled - no weight entered");
            //    return;
            //}

            line.ScannedQuantity -= barcode.UoMRate / line.UoMRate;
            //line.ScannedWeight -= weight ?? 0m;

            await InvokeAsync(StateHasChanged);
        }
        catch (Exception e)
        {
            await Toast.Error(e.Message);
        }
    }

    async Task SaveScan()
    {
        using var operation = _session.TryBeginOperation();
        if (operation is null)
        {
            await Toast.Warning("Wait for the current scan or operation to finish, then save again.");
            return;
        }

        if (ScansNeedingReview.Count > 0)
        {
            await Toast.Warning("Scanned Returns lines are no longer available. Review the missing scans before saving; reload the order to start a new scan session.");
            return;
        }

        ActionSaveScan.Result = null!;
        await ActionFactory.ExecuteAppActionAsync(ActionSaveScan, confirm: true, showToast: true);
        await InvokeAsync(StateHasChanged);
    }

    private List<ReturnsLineVM> PrepareSaveSnapshot()
    {
        return ReturnsItems.Where(x => x.NSLineQuantityPacked != 0)
            .Select(x => new ReturnsLineVM
            {
                NetsuiteOrderInternalId = x.NetsuiteOrderInternalId,
                OrderNumber = x.OrderNumber,
                OrderType = x.OrderType,
                OrderStatus = x.OrderStatus,
                TransferCategory = x.TransferCategory,

                NetsuiteFromLocationInternalId = x.NetsuiteFromLocationInternalId,
                NetsuiteToLocationInternalId = x.NetsuiteToLocationInternalId,

                NetsuiteFromSubsidiaryInternalId = x.NetsuiteFromSubsidiaryInternalId,
                NetsuiteSubsidiaryDefaultBOInternalId = x.NetsuiteSubsidiaryDefaultBOInternalId,
                NetsuiteToSubsidiaryInternalId = x.NetsuiteToSubsidiaryInternalId,

                LocationName = x.LocationName,
                LocationUsedBin = x.LocationUsedBin,

                LineSequenceNumber = x.LineSequenceNumber,
                TransactionLineType = x.TransactionLineType,

                NetsuiteMaterialInternalId = x.NetsuiteMaterialInternalId,
                MaterialCode = x.MaterialCode,
                MaterialName = x.MaterialName,
                MaterialWeight = x.MaterialWeight,

                NetsuiteMaterialPrefferedBinId = x.NetsuiteMaterialPrefferedBinId,
                NetsuiteMaterialVendorAssignedBin = x.NetsuiteMaterialVendorAssignedBin,

                LineQuantity = x.LineQuantity,
                LineQuantityPacked = x.LineQuantityPacked,
                LineQuantityBackOrdered = x.LineQuantityBackOrdered,

                NetsuiteUoMInternalId = x.NetsuiteUoMInternalId,
                UoMName = x.UoMName,
                UoMRate = x.UoMRate,

                ScanCount = x.ScanCount,
                IsBad = x.IsBad,
                ScannedQuantity = RoundOfNearestHundredThousands(x.ScannedQuantity),
                ScannedWeight = x.ScannedWeight
            })
            .ToList();

    }

    //async void ToggleWeight()
    //{
    //    ChangeWeight = await GetWeightAsync("", "");
    //}

    private bool IsActionPanelCollapsed;
    private void ToggleActionPanel()
    {
        IsActionPanelCollapsed = !IsActionPanelCollapsed;
    }

    private bool NegateQuantity;
    private void ToggleNegateQuantity()
    {
        NegateQuantity = !NegateQuantity;
    }

    private bool ManualEntry = false;
    private bool ValidManual => IsValidForManualEntry(LastScanned);

    private bool IsValidForManualEntry(ReturnsLineVM? row)
    {
        return row is not null
            && (row.NSLineQuantityPacked >= GlobalState.ManualEntryThreshold
                || row.NSLineQuantityReceived >= GlobalState.ManualEntryThreshold
                || row.ScannedQuantity >= GlobalState.ManualEntryThreshold)
            && row.ScanCount >= GlobalState.ManualEntryThreshold;
    }

    private void ToggleManualEntry()
    {
        ManualEntry = !ManualEntry;
        NegateQuantity = false;
    }

    //private async Task<decimal?> GetWeightAsync(string itemName, string uomName)
    //{
    //    IsWeightDialogOpen = true;

    //    try
    //    {
    //        return await Dialog.OpenAsync<WeightInputDialog>(
    //            "Weight Input",
    //            new Dictionary<string, object>
    //            {
    //                { "ItemName", itemName },
    //                { "UomName", uomName }
    //            },
    //            new DialogOptions());
    //    }
    //    finally
    //    {
    //        IsWeightDialogOpen = false;
    //    }
    //}

    private async Task Refresh()
    {
        using var operation = _session.TryBeginOperation();
        if (operation is null)
        {
            await Toast.Warning("Wait for the current scan or operation to finish, then refresh again.");
            return;
        }

        // Snapshot current scanned state before refreshing
        var scannedState = ReturnsItems.Concat(ScansNeedingReview)
            .GroupBy(x => new
            {
                x.LineSequenceNumber,
                x.NetsuiteMaterialInternalId,
                x.IsBad
            })
            .ToDictionary(
                g => g.Key,
                g => new
                {
                    ScannedQuantity = g.First().ScannedQuantity,
                    ScannedWeight = g.First().ScannedWeight,
                    ScanCount = g.First().ScanCount,
                    Original = g.First()
                });

        // Reload PO items
        ActionGetReturnsItems.Result = null!;
        await ActionFactory.ExecuteAppActionAsync(ActionGetReturnsItems);
        if (ActionGetReturnsItems.Result is not { Success: true }) return;
        SelectedLine = null;
        LastScanned = null;

        // Restore scanned state
        foreach (var item in ReturnsItems)
        {
            var key = new
            {
                item.LineSequenceNumber,
                item.NetsuiteMaterialInternalId,
                item.IsBad
            };

            if (scannedState.TryGetValue(key, out var scanned))
            {
                item.ScannedQuantity = scanned.ScannedQuantity;
                item.ScannedWeight = scanned.ScannedWeight;
                item.ScanCount = scanned.ScanCount;
            }
        }

        // A returned line with no packable quantity is also omitted from the
        // visible/saveable rows; keep its scans in review instead of losing them.
        var restoredKeys = ReturnsItems.Where(x => x.NSLineQuantityPacked > 0)
            .Select(x => new { x.LineSequenceNumber, x.NetsuiteMaterialInternalId, x.IsBad })
            .ToHashSet();
        ScansNeedingReview = scannedState
            .Where(x => x.Value.ScannedQuantity > 0 && !restoredKeys.Contains(x.Key))
            .Select(x => x.Value.Original)
            .ToList();

        if (ScansNeedingReview.Count > 0)
            await Toast.Warning("Some scanned Returns lines disappeared after refresh. Their scans are preserved for review; saving is blocked until the order is reconciled.");

        await InvokeAsync(StateHasChanged);
    }

    public async ValueTask DisposeAsync()
    {
        MarkScansClean();
        BroadcastService.BroadcastReceived -= HandleItemScan;

        await DisposeLastScannedPanel();
    }
}
