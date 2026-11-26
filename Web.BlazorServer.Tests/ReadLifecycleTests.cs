using System.Reflection;
using NSubstitute;
using Radzen;
using Shared.Entities;
using Web.BlazorServer.Components.Base;
using Web.BlazorServer.Components.Custom;
using Web.BlazorServer.Defaults;
using Web.BlazorServer.Handlers.Repositories.Others;
using Web.BlazorServer.Services.Implementation;
using Web.BlazorServer.Services.Repositories;
using Web.BlazorServer.ViewModels.Abstraction;
using Web.BlazorServer.ViewModels.Others;
using Xunit;

namespace Web.BlazorServer.Tests;

public class ReadLifecycleTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Inject(object component, string name, object value)
        => (component.GetType().GetProperty(name, Private) ?? typeof(BaseComponent).GetProperty(name, Private))!.SetValue(component, value);
    private static Task<T> Call<T>(object component, string method, params object[] args)
        => (Task<T>)component.GetType().GetMethod(method, Private)!.Invoke(component, args)!;
    private static Task Load(QuickVirtualizedDropdown<ItemsVM> dropdown, string filter = "")
        => (Task)dropdown.GetType().GetMethod("LoadDataAsync", Private)!.Invoke(dropdown, [new LoadDataArgs { Filter = filter, Top = 5 }])!;
    private static T? Field<T>(object component, string name) => (T?)(component.GetType().GetField(name, Private)?.GetValue(component)
        ?? component.GetType().GetProperty(name, Private)?.GetValue(component));

    [Theory]
    [InlineData("busy")]
    [InlineData("failure")]
    [InlineData("cancelled")]
    [InlineData("empty")]
    public async Task Item_picker_preserves_outcomes_and_background_reads_do_not_toast(string outcome)
    {
        var handler = Substitute.For<IItemsHandler>();
        Exception? error = outcome switch
        {
            "busy" => new GridAdmissionBusyException(),
            "failure" => new InvalidOperationException("failed"),
            "cancelled" => new OperationCanceledException(),
            _ => null
        };
        handler.GetItemsDataGridAsync(Arg.Any<DataGridIntent>(), Arg.Any<CancellationToken>())
            .Returns(_ => error is null
                ? Task.FromResult(((IEnumerable<ItemsVM>)Array.Empty<ItemsVM>(), 0))
                : Task.FromException<(IEnumerable<ItemsVM>, int)>(error));
        var toast = Substitute.For<IToastService>();
        var picker = new ItemDataGrid();
        Inject(picker, "ItemsHandler", handler);
        Inject(picker, "AppActionFactory", new AppActionFactory(toast, new BusyService()));
        var read = Call<DataGridResultVM<ItemsVM>>(picker, "LoadDataAsync", new DataGridIntent());
        if (error is null) Assert.Empty((await read).Items);
        else if (error is OperationCanceledException) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        else Assert.Same(error, await Assert.ThrowsAsync(error.GetType(), () => read));
        Assert.Empty(toast.ReceivedCalls());
        await picker.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Item_picker_links_grid_intent_and_disposal_to_handler(bool dispose)
    {
        var handler = Substitute.For<IItemsHandler>();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GetItemsDataGridAsync(Arg.Any<DataGridIntent>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            var token = call.ArgAt<CancellationToken>(1);
            entered.SetResult(token);
            await Task.Delay(Timeout.Infinite, token);
            return ((IEnumerable<ItemsVM>)Array.Empty<ItemsVM>(), 0);
        });
        var picker = new ItemDataGrid();
        Inject(picker, "ItemsHandler", handler);
        Inject(picker, "AppActionFactory", new AppActionFactory(Substitute.For<IToastService>(), new BusyService()));
        using var caller = new CancellationTokenSource();
        var read = Call<DataGridResultVM<ItemsVM>>(picker, "LoadDataAsync", new DataGridIntent { CancellationToken = caller.Token });
        var upstream = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (dispose) await picker.DisposeAsync(); else caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(upstream.IsCancellationRequested);
        if (!dispose) await picker.DisposeAsync();
    }

    private static QuickVirtualizedDropdown<ItemsVM> Dropdown(BusyService busy, IToastService toast)
    {
        var dropdown = new QuickVirtualizedDropdown<ItemsVM> { Id = "units", BackgroundRead = true };
        Inject(dropdown, "AppBusyService", busy);
        Inject(dropdown, "AppActionFactory", new AppActionFactory(toast, busy));
        Inject(dropdown, "BackgroundFeedback", new BackgroundReadFeedback(toast, TimeProvider.System));
        return dropdown;
    }

    [Fact]
    public async Task Obsolete_dropdown_failure_is_silent_and_does_not_clear_newer_busy_state()
    {
        var busy = new BusyService();
        var toast = Substitute.For<IToastService>();
        var dropdown = Dropdown(busy, toast);
        var first = new TaskCompletionSource<(IEnumerable<ItemsVM>, int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<(IEnumerable<ItemsVM>, int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        CancellationToken oldToken = default;
        dropdown.CancellableDataGetter = (_, ct) => { if (++calls == 1) { oldToken = ct; return first.Task; } return second.Task; };
        var oldLoad = Load(dropdown, "old");
        var newLoad = Load(dropdown, "new");
        Assert.True(oldToken.IsCancellationRequested);
        first.SetException(new GridAdmissionBusyException());
        await oldLoad;
        Assert.True(busy.IsBusy("units"));
        Assert.Null(Field<string>(dropdown, "LoadError"));
        Assert.Empty(toast.ReceivedCalls());
        second.SetResult(([new ItemsVM { Id = 7 }], 1));
        await newLoad;
        Assert.False(busy.IsBusy("units"));
        Assert.Equal(7, Assert.Single(Field<List<ItemsVM>>(dropdown, "Data")!).Id);
        await dropdown.DisposeAsync();
    }

    [Fact]
    public async Task Dropdown_busy_has_local_recovery_and_retry_uses_latest_filter()
    {
        var toast = Substitute.For<IToastService>();
        var dropdown = Dropdown(new BusyService(), toast);
        dropdown.FilterTarget = nameof(ItemsVM.Name);
        var calls = 0;
        dropdown.CancellableDataGetter = (intent, _) =>
        {
            Assert.Equal("needle", intent.Filters.Single().Value);
            return ++calls == 1 ? Task.FromException<(IEnumerable<ItemsVM>, int)>(new GridAdmissionBusyException())
                : Task.FromResult(((IEnumerable<ItemsVM>)Array.Empty<ItemsVM>(), 0));
        };
        await Load(dropdown, "needle");
        Assert.Contains("busy", Field<string>(dropdown, "LoadError"));
        toast.Received(1).Warning(Arg.Any<string>(), Arg.Any<string?>());
        await (Task)dropdown.GetType().GetMethod("RetryAsync", Private)!.Invoke(dropdown, null)!;
        Assert.Null(Field<string>(dropdown, "LoadError"));
        Assert.Empty(Field<List<ItemsVM>>(dropdown, "Data")!);
        await dropdown.DisposeAsync();
    }

    [Fact]
    public async Task Dropdown_disposal_cancels_provider_and_prevents_late_feedback()
    {
        var toast = Substitute.For<IToastService>();
        var dropdown = Dropdown(new BusyService(), toast);
        var release = new TaskCompletionSource<(IEnumerable<ItemsVM>, int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken upstream = default;
        dropdown.CancellableDataGetter = (_, ct) => { upstream = ct; return release.Task; };
        var read = Load(dropdown);
        await dropdown.DisposeAsync();
        Assert.True(upstream.IsCancellationRequested);
        release.SetException(new GridAdmissionBusyException());
        await read;
        Assert.Empty(toast.ReceivedCalls());
    }

    private sealed class Clock : TimeProvider
    {
        public long Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now;
    }

    [Fact]
    public void Busy_warnings_are_bounded_per_circuit_with_ten_second_expiry()
    {
        var clock = new Clock();
        var toast = Substitute.For<IToastService>();
        var firstCircuit = new BackgroundReadFeedback(toast, clock);
        firstCircuit.AdmissionBusy();
        firstCircuit.AdmissionBusy();
        clock.Now = TimeSpan.FromSeconds(9).Ticks;
        firstCircuit.AdmissionBusy();
        toast.Received(1).Warning(Arg.Any<string>(), Arg.Any<string?>());
        new BackgroundReadFeedback(toast, clock).AdmissionBusy();
        toast.Received(2).Warning(Arg.Any<string>(), Arg.Any<string?>());
        clock.Now = TimeSpan.FromSeconds(10).Ticks;
        firstCircuit.AdmissionBusy();
        toast.Received(3).Warning(Arg.Any<string>(), Arg.Any<string?>());
    }

    [Fact]
    public async Task Background_policy_keeps_failure_and_mutation_defaults_keep_feedback()
    {
        var toast = Substitute.For<IToastService>();
        var factory = new AppActionFactory(toast, new BusyService());
        var result = await factory.RunAsync<int>(() => throw new InvalidOperationException(), AppActionOptionPresets.BackgroundRead("read"));
        Assert.False(result.IsSuccess);
        Assert.Empty(toast.ReceivedCalls());
        await factory.RunAsync(() => throw new InvalidOperationException(), AppActionOptionPresets.Confirmed("save"));
        toast.Received(1).Error(Arg.Any<string>(), Arg.Any<string?>());
    }
}
