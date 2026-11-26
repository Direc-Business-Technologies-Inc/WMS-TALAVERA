using Integration.NS.Implementations.Others;
using Integration.NS.Implementations.Others.Caching;
using Integration.NS.Services;
using Integration.NS.Tests.Fakes;
using Shared.Entities;
using Shared.Services.Repository;
using Xunit;

namespace Integration.NS.Tests.Implementations.Caching;

public class CachedItemsReadLifecycleTests
{
    private sealed class User(Guid id, int subsidiary = 1) : ICurrentUserService
    {
        public Guid UserId => id;
        public string UserName => "test";
        public int NsSubsidiaryId => subsidiary;
        public void SetUser(Guid id, string name, int subsidiaryId) { }
        public void SetUser(Guid id, string name) { }
        public void SetUser(Guid id) { }
    }

    private static CachedItemsIntegration Decorator(CountingNetSuiteClient client, GridCacheStore store, Guid userId)
        => new(new ItemsIntegration(client, new SuiteQLQueryBuilderFactoryService()), new GridResultCache(store, null, new User(userId)));

    [Fact]
    public async Task Decorator_preserves_fresh_bypass_and_generation_invalidation()
    {
        using var store = new GridCacheStore(100, TimeSpan.FromMinutes(1));
        var client = new CountingNetSuiteClient();
        var integration = Decorator(client, store, Guid.NewGuid());
        await integration.GetItemsDataGridAsync(new());
        await integration.GetItemsDataGridAsync(new());
        Assert.Equal(1, client.ExecuteSuiteQlCalls);
        await integration.GetItemsDataGridAsync(new() { ReadPolicy = GridReadPolicy.Fresh });
        Assert.Equal(2, client.ExecuteSuiteQlCalls);
        store.Invalidate(CachedItemsIntegration.EntityName);
        await integration.GetItemsDataGridAsync(new());
        Assert.Equal(3, client.ExecuteSuiteQlCalls);
    }

    [Fact]
    public async Task Already_cancelled_caller_never_dispatches()
    {
        using var store = new GridCacheStore(100, TimeSpan.FromMinutes(1));
        var client = new CountingNetSuiteClient();
        using var caller = new CancellationTokenSource();
        caller.Cancel();
        var integration = Decorator(client, store, Guid.NewGuid());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => integration.GetItemsDataGridAsync(new(), caller.Token));
        Assert.Equal(0, client.ExecuteSuiteQlCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task First_waiter_leaving_does_not_cancel_remaining_waiter(bool location)
    {
        using var store = new GridCacheStore(100, TimeSpan.FromMinutes(1));
        var client = new CountingNetSuiteClient();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.BeforeQuery = async (_, ct) => { entered.TrySetResult(ct); await release.Task.WaitAsync(ct); };
        var integration = Decorator(client, store, Guid.NewGuid());
        using var caller = new CancellationTokenSource();
        Task<(IEnumerable<Application.DataTransferObjects.Others.ItemsDTO> Data, int Count)> Read(CancellationToken ct)
            => location ? integration.GetItemsByLocationDataGridAsync(new(), 5, 1, ct) : integration.GetItemsDataGridAsync(new(), ct);
        var first = Read(caller.Token);
        var upstream = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = Read(default);
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(upstream.IsCancellationRequested);
        release.SetResult();
        Assert.Empty((await second.WaitAsync(TimeSpan.FromSeconds(5))).Data);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Last_waiter_leaving_signals_underlying_query(bool location)
    {
        using var store = new GridCacheStore(100, TimeSpan.FromMinutes(1));
        var client = new CountingNetSuiteClient();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.BeforeQuery = async (_, ct) =>
        {
            entered.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { stopped.TrySetResult(); }
        };
        using var caller = new CancellationTokenSource();
        var integration = Decorator(client, store, Guid.NewGuid());
        var read = location ? integration.GetItemsByLocationDataGridAsync(new(), 5, 1, caller.Token)
            : integration.GetItemsDataGridAsync(new(), caller.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Deferred_factory_uses_snapshot_and_location_and_user_scopes_remain_separate()
    {
        using var store = new GridCacheStore(100, TimeSpan.FromMinutes(1));
        var client = new CountingNetSuiteClient();
        var user = Guid.NewGuid();
        var integration = Decorator(client, store, user);
        var intent = new DataGridIntent { Filters = [new() { Property = "id", Value = 17, ComparisonOperator = ComparisonOperatorEnum.Equals }] };
        var queries = new List<string>();
        client.BeforeQuery = (query, _) => { queries.Add(query); return Task.CompletedTask; };
        var read = integration.GetItemsDataGridAsync(intent);
        intent.Filters[0].Value = 99;
        await read;
        Assert.Contains(queries, query => query.Contains("17"));
        Assert.All(queries, query => Assert.DoesNotContain("99", query));
        var before = client.ExecuteSuiteQlCalls;
        await integration.GetItemsByLocationDataGridAsync(new(), 5, 1);
        Assert.True(client.ExecuteSuiteQlCalls > before);
        before = client.ExecuteSuiteQlCalls;
        await integration.GetItemsByLocationDataGridAsync(new(), 6, 1);
        Assert.True(client.ExecuteSuiteQlCalls > before);
        before = client.ExecuteSuiteQlCalls;
        await integration.GetItemsByLocationDataGridAsync(new(), 6, 2);
        Assert.True(client.ExecuteSuiteQlCalls > before);
        before = client.ExecuteSuiteQlCalls;
        await Decorator(client, store, Guid.NewGuid()).GetItemsByLocationDataGridAsync(new(), 6, 1);
        Assert.True(client.ExecuteSuiteQlCalls > before);
    }
}
