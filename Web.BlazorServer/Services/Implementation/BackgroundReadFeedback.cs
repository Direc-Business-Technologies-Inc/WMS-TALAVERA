using Web.BlazorServer.Services.Repositories;

namespace Web.BlazorServer.Services.Implementation;

/// <summary>Scoped to one Blazor circuit; suppression never affects read execution.</summary>
public sealed class BackgroundReadFeedback(IToastService toastService, TimeProvider clock) : IBackgroundReadFeedback
{
    private long? _lastWarning;
    private readonly object _gate = new();

    public void AdmissionBusy()
    {
        lock (_gate)
        {
            var now = clock.GetTimestamp();
            if (_lastWarning is { } last && clock.GetElapsedTime(last, now) < TimeSpan.FromSeconds(10))
                return;
            _lastWarning = now;
        }
        toastService.Warning("NetSuite is busy. Retry loading the options.");
    }
}
