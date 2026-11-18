using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Mvc.Filters;
using Radzen;
using Radzen.Blazor;
using Shared.Entities;
using Shared.Kernel;
using Shared.Libraries.Utilities;
using Web.BlazorServer.Components.Custom;
using Web.BlazorServer.Components.Shared.Abstraction;
using Web.BlazorServer.Defaults;
using Web.BlazorServer.Handlers.Repositories.Transaction.Receiving;
using Web.BlazorServer.Services.Repositories;
using Web.BlazorServer.ViewModels.Abstraction;
using Web.BlazorServer.ViewModels.Transaction.Receiving;

namespace Web.BlazorServer.Components.Pages.Transaction.Receiving.Components;

public partial class PurchaseOrderGrid
{
    [Inject] IReceivingHandler ReceivingHandler { get; set; } = default!;
    [Inject] IGridSettingsService GridSettingsService { get; set; } = default!;
    AppDataGrid<PurchaseOrderDataGridVM> PurchaseOrderDataGrid { get; set; }
    DataGridSettings PurchaseOrderDataGridSettings { get; set; }

    PurchaseOrderStatusVM? StatusFilter = null;
    PrintStatus SelectedPrintStatus = PrintStatus.ForPrinting;
    DateTime? DateRangeStart;
    DateTime? DateRangeEnd;
    bool dateRangeApplied;
    DateTime? ReceivedDateStart;
    DateTime? ReceivedDateEnd;
    Task OnGridDataLoaded()
    {
        return Task.CompletedTask;
    }

    async Task DateFiltersChanged((DateTime? OrderStart, DateTime? OrderEnd, DateTime? ReceivedStart, DateTime? ReceivedEnd) range)
    {
        DateRangeStart = range.OrderStart;
        DateRangeEnd = range.OrderEnd;
        dateRangeApplied = DateRangeStart.HasValue;
        ReceivedDateStart = range.ReceivedStart;
        ReceivedDateEnd = range.ReceivedEnd;
        await ReloadFirstPageAsync();
    }

    async Task ReloadFirstPageAsync()
    {
        if (PurchaseOrderDataGrid.DataGrid.CurrentPage == 0)
            await PurchaseOrderDataGrid.DataGrid.Reload();
        else
            await PurchaseOrderDataGrid.DataGrid.GoToPage(0);
    }

    Task RefreshPrintStatusAsync() => PurchaseOrderDataGrid.RefreshFirstPageOrThrowAsync();
    Task SyncAsync() => PurchaseOrderDataGrid.ReloadFirstPageAsync();

    async Task PrintStatusChanged(PrintStatus status)
    {
        SelectedPrintStatus = status;
        if (PurchaseOrderDataGrid.DataGrid.CurrentPage == 0)
            await PurchaseOrderDataGrid.DataGrid.Reload();
        else
            await PurchaseOrderDataGrid.DataGrid.GoToPage(0);
    }

    string ActionGetPurchaseOrders { get; } = EnumHelper.GetEnumDescription(AppActions.GetAllPurchaseOrders);

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            await base.OnAfterRenderAsync(firstRender);

            await LoadGridSettings();
            await InvokeAsync(StateHasChanged);
        }
    }

    async Task LoadGridSettings()
    {
        await GridSettingsService.SetGridSettings(PurchaseOrderDataGrid.DataGrid, settings => PurchaseOrderDataGridSettings = settings ?? new());
        GridSettingsLoaded = true;
    }

    void PrepareIntent(DataGridIntent intent)
    {
        ReceivingReceiptPrintStatusFilter.ApplyToTransactions(intent, SelectedPrintStatus);
        intent.Filters.Add(DataGridFilterUtilities.Equal("IncludeCompletedReceived", true));
        if (dateRangeApplied)
            PrintStatusFilter.ApplyDateRange(intent, DateRangeStart, DateRangeEnd);
        PrintStatusFilter.ApplyDateRange(intent, ReceivedDateStart, ReceivedDateEnd, "ReceivedDate");
    }

    async Task<DataGridResultVM<PurchaseOrderDataGridVM>> LoadDataAsync(DataGridIntent intent)
    {
        var action = await AppActionFactory.RunAsync(async () =>
        {
            AppBusyService.SetBusy(ActionGetPurchaseOrders, true);

            if (intent.Sorts.Count == 0)
            {
                intent.Sorts.Add(new()
                {
                    Property = "Date",
                    Direction = SortDirectionEnum.Descending
                });

                intent.Sorts.Add(new()
                {
                    Property = "ReferenceNumber",
                    Direction = SortDirectionEnum.Descending
                });
            }

            var result = await ReceivingHandler.GetPurchaseOrderDataGridAsync(intent);
            return result;

            throw new Exception("Invalid source for receiving grid");
        }, AppActionOptionPresets.Loading(ActionGetPurchaseOrders));

        AppBusyService.SetBusy(ActionGetPurchaseOrders, false);
        action.ThrowIfUnsuccessful();
        return DataGridResultVM<PurchaseOrderDataGridVM>.New(action.Result.Data ?? [], action.Result.Count);
    }

    Task<(IEnumerable<PurchaseOrderStatusVM>, int)> GetPurchaseOrderStatuses(DataGridIntent intent)
    {
        return ReceivingHandler.GetPurchaseOrderStatuses(intent);
    }

    async Task ApplyStatusFilter(RadzenDataGridColumn<PurchaseOrderDataGridVM> column)
    {

        column.ClearFilters();
        if (StatusFilter is null)
        {
            await PurchaseOrderDataGrid.DataGrid.Reload();
            return;
        }

        column.SetFilterOperator(FilterOperator.Equals);
        column.SetFilterValue(StatusFilter.Name);
        column.SetLogicalFilterOperator(LogicalFilterOperator.And);

        await PurchaseOrderDataGrid.DataGrid.Reload();
    }

    void ViewPurchaseOrder(PurchaseOrderDataGridVM purchaseOrder) => NavManager.NavigateTo($"/transactions/purchasing/receiving/purchase-order/view?ref={purchaseOrder.ReferenceNumber}", true);
}
