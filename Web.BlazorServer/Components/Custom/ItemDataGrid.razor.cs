using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Radzen;
using Shared.Entities;
using Web.BlazorServer.Components.Shared.Abstraction;
using Web.BlazorServer.Defaults;
using Web.BlazorServer.Handlers.Repositories.Others;
using Web.BlazorServer.Services.Repositories;
using Web.BlazorServer.ViewModels.Abstraction;
using Web.BlazorServer.ViewModels.Others;

namespace Web.BlazorServer.Components.Custom;

partial class ItemDataGrid : IAsyncDisposable
{

    [Parameter] public string? Id { get; set; } = "items_datagrid";
    [Parameter] public int? LocationId { get; set; }
    [Parameter] public int? SubsidiaryId { get; set; }
    [Parameter] public EventCallback<List<ItemsVM>> OnItemsSelected { get; set; }
    [Parameter] public SelectionModes SelectionMode { get; set; } = SelectionModes.Single;
    [Parameter] public List<AppFilterDescriptor> Filters { get; set; } = [];
    [Inject] IGridSettingsService GridSettingsService { get; set; } = default!;
    [Inject] IItemsHandler ItemsHandler { get; set; } = default!;

    private AppDataGrid<ItemsVM> DataGrid { get; set; } = default!;
    private DataGridSettings DataGridSettings = new();
    private readonly string ActionGetItems = "Get Items List";
    private List<ItemsVM> SelectedItems { get; set; } = [];
    private string? SearchText { get; set; }
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;
    private CancellationTokenSource? _searchDebounce;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);
        if (firstRender)
        {
            if (!GridSettingsLoaded) await LoadGridSettings();
        }
    }

    async Task<DataGridResultVM<ItemsVM>> LoadDataAsync(DataGridIntent intent)
    {
        if (_disposed) throw new OperationCanceledException();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(intent.CancellationToken, _lifetime.Token);
        var ct = cancellation.Token;
        intent = intent.Snapshot();
        intent.CancellationToken = ct;
        var location = LocationId;
        var subsidiary = SubsidiaryId;
        var action = await AppActionFactory.RunAsync(async () =>
        {
            ct.ThrowIfCancellationRequested();
            var response = location is null
                ? await ItemsHandler.GetItemsDataGridAsync(intent, ct)
                : await ItemsHandler.GetItemsAtLocationDataGridAsync(intent, location.Value, subsidiary, ct);
            ct.ThrowIfCancellationRequested();
            return response;
        }, AppActionOptionPresets.BackgroundRead(ActionGetItems));

        ct.ThrowIfCancellationRequested();
        action.ThrowIfUnsuccessful();
        return DataGridResultVM<ItemsVM>.New(action.Result.Data ?? [], action.Result.Count);
    }

    private void PrepareItemIntent(DataGridIntent intent)
    {
        var searchText = SearchText;
        if (!string.IsNullOrWhiteSpace(searchText))
        {
            intent.Filters.Add(new AppFilterDescriptor
            {
                LogicalOperator = LogicalOperatorEnum.OR,
                Filters = new[] { nameof(ItemsVM.ItemNumber), nameof(ItemsVM.Name), nameof(ItemsVM.Description) }
                    .Select(property => new AppFilterDescriptor
                {
                    Property = property,
                    Value = searchText,
                    FilterValueType = FilterValueTypeEnum.String,
                    ComparisonOperator = ComparisonOperatorEnum.Contains
                }).ToList()
            });
        }
        intent.Filters.AddRange(new DataGridIntent { Filters = Filters }.Snapshot().Filters);
    }

    // RadzenTextBox splats unmatched attributes straight onto its <input>, so
    // these handlers fire per keystroke / key press regardless of the
    // component's own value pipeline. Do NOT set Immediate: it binds oninput
    // itself and would shadow this handler. One-way Value + @oninput is the
    // same pattern the mobile search boxes use.
    void OnSearchInput(ChangeEventArgs e)
    {
        SearchText = e.Value?.ToString();

        _searchDebounce?.Cancel();
        _searchDebounce?.Dispose();
        _searchDebounce = new CancellationTokenSource();

        _ = RunDebouncedSearchAsync(_searchDebounce.Token);
    }

    // Enter commits the search immediately instead of waiting out the debounce.
    // (Radzen's onchange path also fires on Enter, but it only writes its own
    // Value - the search itself is driven from here.)
    async Task OnSearchKeyDown(KeyboardEventArgs e)
    {
        if (e.Key != "Enter") return;

        CancelPendingSearch();

        await RunSearch();
    }

    async Task RunDebouncedSearchAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(400, ct);

            if (ct.IsCancellationRequested) return;

            await InvokeAsync(RunSearch);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer keystroke - stay silent.
        }
    }

    async Task ClearSearch()
    {
        SearchText = null;

        CancelPendingSearch();

        await RunSearch();
    }

    void CancelPendingSearch()
    {
        _searchDebounce?.Cancel();
        _searchDebounce?.Dispose();
        _searchDebounce = null;
    }

    async Task RunSearch()
    {
        SearchText = SearchText?.Trim();

        // The shared grid owns supersession and cancels its previous intent.
        await DataGrid.ReloadDataAsync();
    }

    async Task LoadGridSettings()
    {
        await GridSettingsService.SetGridSettings(DataGrid.DataGrid, settings => DataGridSettings = settings ?? new());
        GridSettingsLoaded = true;

        await DataGrid.DataGrid.ReloadSettings();
        await DataGrid.DataGrid.Reload();
    }

    async Task Submit()
    {
        if (OnItemsSelected.HasDelegate)
            await OnItemsSelected.InvokeAsync(SelectedItems);
    }

    async Task SelectItem(ItemsVM item)
    {
        var selectedItem = SelectedItems.FirstOrDefault(x => x.ItemNumber == item.ItemNumber);

        if (SelectionMode == SelectionModes.Single)
        {
            SelectedItems.Clear();
            SelectedItems.Add(item);
            await Submit();
        }
        else if (SelectionMode == SelectionModes.Multiple)
        {
            if (selectedItem is not null)
            {
                SelectedItems.Remove(selectedItem);
            }
            else
            {
                SelectedItems.Add(item);
            }
        }
    }

    // "All" refers to the rows of the currently loaded page only; paging
    // through the whole data set is intentionally not triggered from here.
    List<ItemsVM> PageItems => DataGrid?.DGResult.Items?.ToList() ?? [];

    bool? GetSelectionHeaderState()
    {
        var pageItems = PageItems;
        return SelectAllHeader.Compute(
            pageItems.Count,
            pageItems.Count(item => SelectedItems.Any(x => x.ItemNumber == item.ItemNumber)));
    }

    async Task ToggleAllItems(bool? value)
    {
        // Selecting the whole page only makes sense for multi-select grids.
        if (SelectionMode != SelectionModes.Multiple)
            return;

        bool select = value == true;

        foreach (var item in PageItems)
        {
            bool isSelected = SelectedItems.Any(x => x.ItemNumber == item.ItemNumber);

            // SelectItem toggles in Multiple mode, so only touch items whose
            // state actually differs from the requested one.
            if (select != isSelected)
                await SelectItem(item);
        }

        await InvokeAsync(StateHasChanged);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _searchDebounce?.Cancel();
        _searchDebounce?.Dispose();
        _searchDebounce = null;
        _lifetime.Cancel();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
        await Task.CompletedTask;
    }

    public enum SelectionModes
    {
        Single,
        Multiple
    }
}
