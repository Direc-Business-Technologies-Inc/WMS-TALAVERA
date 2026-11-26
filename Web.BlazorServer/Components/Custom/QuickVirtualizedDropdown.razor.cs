using Microsoft.AspNetCore.Components;
using Radzen;
using Radzen.Blazor;
using Shared.Entities;
using Web.BlazorServer.Components.Base;
using Web.BlazorServer.Helpers;
using Web.BlazorServer.Services.Implementation;
using Web.BlazorServer.ViewModels.Others;
using Web.BlazorServer.Defaults;
using Web.BlazorServer.Services.Repositories;

namespace Web.BlazorServer.Components.Custom;

/// <summary>
/// Virtualized remote options with latest-generation publication. Background
/// reads opt into local recovery and circuit-bounded admission-busy feedback.
/// </summary>
/// <typeparam name="TItem"></typeparam>
public partial class QuickVirtualizedDropdown<TItem> : BaseComponent, IAsyncDisposable where TItem : class
{
    [Parameter] public TItem? Value { get; set; } = null;
    [Parameter] public EventCallback<TItem> ValueChanged { get; set; }
    [Parameter] public DataProvider? DataGetter { get; set; }
    /// <summary>
    /// Optional cancellation-aware provider. When supplied it is preferred
    /// over <see cref="DataGetter"/> so a superseded load or disposal aborts
    /// the in-flight NetSuite request (Req 3.1). Existing single-argument
    /// providers keep working unchanged.
    /// </summary>
    [Parameter] public Func<DataGridIntent, CancellationToken, Task<(IEnumerable<TItem> Data, int Count)>>? CancellableDataGetter { get; set; }
    [Parameter] public string? ActionName { get; set; } = null;
    [Parameter] public string? FilterTarget { get; set; } = null;
    [Parameter] public string? TextProperty { get; set; } = null;
    [Parameter] public string? ValueProperty { get; set; } = null;
    [Parameter] public string? Name { get; set; } = null;
    [Parameter] public string? Id { get; set; } = null;
    [Parameter] public ComparisonOperatorEnum FilterOperator { get; set; } = ComparisonOperatorEnum.Contains;
    [Parameter] public bool AllowClear { get; set; } = true;
    [Parameter] public bool AllowFiltering { get; set; } = true;
    [Parameter] public bool ShowLoadingIndicator { get; set; } = true;
    [Parameter] public bool ShowEmptyTemplate { get; set; } = true;
    [Parameter] public bool Visible { get; set; } = true;
    [Parameter] public bool Disabled { get; set; } = false;
    [Parameter] public bool ReadOnly { get; set; } = false;
    [Parameter] public bool Multiple { get; set; } = false;
    [Parameter] public RenderFragment? LoadingIndicator { get; set; } = null;
    [Parameter] public RenderFragment? EmptyTemplate { get; set; } = null;
    [Parameter] public bool BackgroundRead { get; set; }
    [Inject] private IBackgroundReadFeedback BackgroundFeedback { get; set; } = default!;
    [Inject] private ILogger<QuickVirtualizedDropdown<TItem>> Logger { get; set; } = default!;

    const int DEFAULT_TAKE_AMOUNT = 5;
    private int DataCount = 0;
    private RadzenDropDown<TItem> Dropdown { get; set; } = default!;
    private List<TItem>? Data { get; set; }  = null;
    private readonly Guid FallbackGuid = Guid.NewGuid();
    private CancellationTokenSource? _loadCts;
    private long _generation;
    private bool _disposed;
    private LoadDataArgs? _lastArgs;
    private string? LoadError;
    private string ActionString => ActionName is not null ? $"{ActionName}({IdString})" : IdString;
    private bool IsBusy => AppBusyService.IsBusy(ActionString);
    public string IdString => Id ?? Dropdown?.UniqueID?.ToString() ?? FallbackGuid.ToString();

    async Task LoadDataAsync(LoadDataArgs args)
    {
        if (_disposed) return;
        var generation = ++_generation;
        _loadCts?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _loadCts = cancellation;
        var ct = cancellation.Token;
        var cancellableGetter = CancellableDataGetter;
        var getter = DataGetter;
        var background = BackgroundRead;
        var actionName = ActionString;
        _lastArgs = new LoadDataArgs { Skip = args.Skip, Top = args.Top, Filter = args.Filter, OrderBy = args.OrderBy };
        LoadError = null;
        AppBusyService.SetBusy(actionName, true);
        var options = background ? AppActionOptionPresets.BackgroundRead(actionName, false)
            : AppActionOptionPresets.Loading(actionName);
        options.ShowLoadingIndicator = false; // Only the current generation may clear busy state.
        using var logScope = Logger?.BeginScope(new Dictionary<string, object>
        {
            ["NetSuiteReadId"] = Guid.NewGuid().ToString("N"),
            ["ReadOperation"] = "Dropdown", ["ReadEntity"] = typeof(TItem).Name
        });

        try
        {
            var action = await AppActionFactory.RunAsync(async () =>
            {

                ct.ThrowIfCancellationRequested();
                var DatagridAdapter = new DataGridIntentAdapter(args);
                DatagridAdapter.AdaptToPagination();
                if (DatagridAdapter.QueryIntent.Take <= 0)
                    DatagridAdapter.QueryIntent.Take = DEFAULT_TAKE_AMOUNT;
                DatagridAdapter.QueryIntent.CancellationToken = ct;

                if (!(string.IsNullOrEmpty(args.Filter) || string.IsNullOrEmpty(FilterTarget)))
                {
                    DatagridAdapter.QueryIntent.Filters.Add(new()
                    {
                        LogicalOperator = LogicalOperatorEnum.AND,
                        Property = FilterTarget,
                        Value = args.Filter,
                        ComparisonOperator = FilterOperator
                    });
                }


                var res = cancellableGetter is not null
                    ? await cancellableGetter(DatagridAdapter.QueryIntent, ct)
                    : await (getter ?? throw new InvalidOperationException("A dropdown data provider is required."))(DatagridAdapter.QueryIntent);

                ct.ThrowIfCancellationRequested();

                return res;
            }, options);

            Logger?.LogInformation("Dropdown read {Entity}: {Outcome}", typeof(TItem).Name,
                _disposed || generation != _generation || ct.IsCancellationRequested ? "superseded/cancelled"
                : action.IsCancelled ? "cancelled" : action.IsSuccess ? "succeeded"
                : action.Exception is GridAdmissionBusyException ? "admission busy" : "failed");

            // Stale or cancelled loads never touch the UI (Req 3.3).
            if (_disposed || generation != _generation || action.IsCancelled || ct.IsCancellationRequested)
                return;

            if (action.IsSuccess)
            {
                Data = [.. action.Result.Data];
                DataCount = action.Result.Count;
            }
            else if (background)
            {
                Data = null;
                DataCount = 0;
                LoadError = action.Exception is GridAdmissionBusyException
                    ? "NetSuite is busy. Retry loading options."
                    : "Could not load options. Retry.";
                if (action.Exception is GridAdmissionBusyException) BackgroundFeedback.AdmissionBusy();
            }
        }
        catch (OperationCanceledException)
        {
            // Navigation-away / superseded load: stop silently (Req 3.3, 5.2).
        }
        finally
        {
            if (generation == _generation)
            {
                _loadCts = null;
                AppBusyService.SetBusy(actionName, false);
            }
        }
    }

    private Task RetryAsync() => _lastArgs is null ? Task.CompletedTask : LoadDataAsync(_lastArgs);

    public void Reset() => Dropdown.Reset();

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        ++_generation;
        _loadCts?.Cancel();
        _loadCts = null;
        AppBusyService.SetBusy(ActionString, false);
        GC.SuppressFinalize(this);
        await Task.CompletedTask;
    }

    public delegate Task<(IEnumerable<TItem> Data, int Count)> DataProvider(DataGridIntent intent);
}
