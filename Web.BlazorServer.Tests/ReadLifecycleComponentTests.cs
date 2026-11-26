using System.Reflection;
using Application.DataTransferObjects.Others.NS;
using Integration.NS.DataTransferObjects.Others;
using Integration.NS.Implementations.Others;
using Integration.NS.Implementations.Others.Caching;
using Integration.NS.Services;
using Application.UseCases.Repositories.Integration.Others;
using Bunit;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Radzen;
using Shared.Entities;
using Shared.Services.Repository;
using Web.BlazorServer.Components.Custom;
using Web.BlazorServer.Components.Security;
using Web.BlazorServer.Components.Shared.Abstraction;
using Web.BlazorServer.Handlers.Repositories.Others;
using Web.BlazorServer.Helpers;
using Web.BlazorServer.Services.Implementation;
using Web.BlazorServer.Services.Repositories;
using Web.BlazorServer.ViewModels.Others;
using Xunit;

namespace Web.BlazorServer.Tests;

public class ReadLifecycleComponentTests : TestContext
{
    private readonly IItemsHandler _items = Substitute.For<IItemsHandler>();
    private readonly IToastService _toast = Substitute.For<IToastService>();
    private readonly INetSuiteApiClientService _client = Substitute.For<INetSuiteApiClientService>();

    public ReadLifecycleComponentTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddSingleton(_client);
        Services.AddSingleton(new NotificationService());
        Services.AddScoped<DialogService>();
        Services.AddScoped<TooltipService>();
        Services.AddScoped<ContextMenuService>();
        Services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor());
        Services.AddScoped<AppAuthenticationService>();
        Services.AddScoped<AuthorizationHelper>();
        Services.AddScoped<UnsavedChangesService>();
        Services.AddSingleton<IBusyService>(new BusyService());
        Services.AddSingleton(_toast);
        Services.AddSingleton<IAppActionFactory>(provider => new AppActionFactory(_toast, provider.GetRequiredService<IBusyService>()));
        Services.AddSingleton<IBackgroundReadFeedback>(new BackgroundReadFeedback(_toast, TimeProvider.System));
        Services.AddSingleton(Substitute.For<IAlertService>());
        Services.AddSingleton(Substitute.For<ICurrentUserService>());
        Services.AddSingleton(Substitute.For<IGridSettingsService>());
        Services.AddSingleton(_items);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Default_initialization_does_not_multiply_upstream_item_queries(bool quickGrid)
    {
        var user = Substitute.For<ICurrentUserService>();
        user.UserId.Returns(Guid.NewGuid());
        using var store = new GridCacheStore(100, TimeSpan.FromMinutes(1));
        var integration = new CachedItemsIntegration(new ItemsIntegration(_client, new SuiteQLQueryBuilderFactoryService()),
            new GridResultCache(store, null, user));
        var dispatches = 0;
        _client.ExecuteSuiteQLQuery<ItemsNSDTO>(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(_ => { Interlocked.Increment(ref dispatches); return Task.FromResult(new NetSuiteResponse<ItemsNSDTO> { items = [], totalResults = 0 }); });
        async Task<(IEnumerable<ItemsVM> Data, int Count)> Read(DataGridIntent intent)
        {
            var result = await integration.GetItemsDataGridAsync(intent, intent.CancellationToken);
            return (result.Data.Select(item => new ItemsVM { Id = item.Id }), result.Count);
        }
        _items.GetItemsDataGridAsync(Arg.Any<DataGridIntent>(), Arg.Any<CancellationToken>())
            .Returns(call => Read(call.ArgAt<DataGridIntent>(0)));
        if (quickGrid)
        {
            var cut = RenderComponent<QuickDataGrid<ItemsVM>>(p => p.Add(x => x.DataGetter, Read).Add(x => x.Columns, builder => { }));
            cut.WaitForAssertion(() => Assert.Equal(1, Volatile.Read(ref dispatches)));
        }
        else
        {
            var cut = RenderComponent<ItemDataGrid>();
            cut.WaitForAssertion(() => Assert.Equal(1, Volatile.Read(ref dispatches)));
        }
        Assert.Equal(1, dispatches);
    }

    [Fact]
    public async Task Picker_grid_retains_same_search_stale_rows_clears_changed_search_and_recovers_empty()
    {
        Exception? failure = null;
        var rows = new[] { new ItemsVM { Id = 1, ItemNumber = "one" } };
        _items.GetItemsDataGridAsync(Arg.Any<DataGridIntent>(), Arg.Any<CancellationToken>())
            .Returns(_ => failure is null ? Task.FromResult(((IEnumerable<ItemsVM>)rows, rows.Length))
                : Task.FromException<(IEnumerable<ItemsVM>, int)>(failure));
        var cut = RenderComponent<ItemDataGrid>();
        var grid = cut.FindComponent<AppDataGrid<ItemsVM>>().Instance;
        await cut.InvokeAsync(() => grid.ReloadDataAsync());
        Assert.Single(grid.DGResult.Items);
        failure = new GridAdmissionBusyException();
        await cut.InvokeAsync(() => grid.ReloadDataAsync());
        Assert.Equal(GridRefreshOutcome.Busy, grid.LastRefreshOutcome);
        Assert.Single(grid.DGResult.Items);
        Assert.Contains("stale", grid.RefreshError);
        cut.Find("input[placeholder='Search items...']").Input("changed");
        await cut.InvokeAsync(() => grid.ReloadDataAsync());
        Assert.Empty(grid.DGResult.Items);
        Assert.Contains("selected scope", grid.RefreshError);
        failure = null;
        rows = [];
        await cut.InvokeAsync(() => grid.ReloadDataAsync());
        Assert.Equal(GridRefreshOutcome.Succeeded, grid.LastRefreshOutcome);
        Assert.Null(grid.RefreshError);
        Assert.Empty(grid.DGResult.Items);
        Assert.Empty(_toast.ReceivedCalls());
    }

    [Fact]
    public async Task Dropdown_renders_error_and_explicit_retry_then_removes_error_on_empty_success()
    {
        var calls = 0;
        var cut = RenderComponent<QuickVirtualizedDropdown<ItemsVM>>(p => p
            .Add(x => x.Id, "units")
            .Add(x => x.BackgroundRead, true)
            .Add(x => x.CancellableDataGetter, (_, _) => ++calls == 1
                ? Task.FromException<(IEnumerable<ItemsVM>, int)>(new GridAdmissionBusyException())
                : Task.FromResult(((IEnumerable<ItemsVM>)Array.Empty<ItemsVM>(), 0))));
        await cut.InvokeAsync(() => (Task)cut.Instance.GetType().GetMethod("LoadDataAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(cut.Instance, [new LoadDataArgs { Top = 5 }])!);
        Assert.Contains("NetSuite is busy", cut.Find("[role='alert']").TextContent);
        await cut.Find("[role='alert'] button").ClickAsync(new());
        Assert.Empty(cut.FindAll("[role='alert']"));
        Assert.True(calls >= 2); // Radzen can request another virtualized page after data changes.
    }
}
