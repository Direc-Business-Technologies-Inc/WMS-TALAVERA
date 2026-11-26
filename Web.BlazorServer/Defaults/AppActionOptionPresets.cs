using Shared.Utilities;

namespace Web.BlazorServer.Defaults;

public class AppActionOptionPresets
{
    // The caller owns recoverable read feedback and, optionally, generation-aware busy state.
    public static AppActionFactoryOptions BackgroundRead(string actionName, bool showLoadingIndicator = true) => new()
    {
        ActionName = actionName,
        ShowLoadingIndicator = showLoadingIndicator,
        ShowConfirmationDialog = false,
        ShowToastOnSuccess = false,
        ShowToastOnFailure = false
    };

    public static AppActionFactoryOptions Loading(string actionName) => new()
    {
        ActionName = actionName,
        ShowLoadingIndicator = true,
        ShowConfirmationDialog = false,
        ShowToastOnSuccess = false,
        ShowToastOnFailure = true
    };

    public static AppActionFactoryOptions Confirmed(string actionName) => new()
    {
        ActionName = actionName,
        ShowLoadingIndicator = true,
        ShowConfirmationDialog = true,
        ShowToastOnSuccess = true,
        ShowToastOnFailure = true
    };

    public static AppActionFactoryOptions Silent(string actionName) => new()
    {
        ActionName = actionName,
        ShowLoadingIndicator = true,
        ShowConfirmationDialog = false,
        ShowToastOnSuccess = true,
        ShowToastOnFailure = true
    };
}
