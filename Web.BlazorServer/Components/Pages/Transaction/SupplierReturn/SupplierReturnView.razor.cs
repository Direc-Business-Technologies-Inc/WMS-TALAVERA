using Mapster;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Web.BlazorServer.Components.Pages.Transaction.InventoryTransferRequest;
using Web.BlazorServer.Components.Security;
using Web.BlazorServer.Components.Shared.Others;
using Web.BlazorServer.Handlers.Repositories.Transaction.SupplierReturn;
using Web.BlazorServer.Helpers;
using Web.BlazorServer.Services.Implementation;
using Web.BlazorServer.Services.Repositories;
using Web.BlazorServer.ViewModels.Transaction.SupplierReturn;

namespace Web.BlazorServer.Components.Pages.Transaction.SupplierReturn;

public partial class SupplierReturnView
{
    [Inject] ISupplierReturnHandler returnHandler { get; set; } = default!;
    [Inject] AppAuthenticationService authService { get; set; } = default!;
    [Inject] IAuthorizationService authorizationService { get; set; } = default!;
    [Inject] IBusyDialogService busyDialogService { get; set; } = default!;
    [SupplyParameterFromQuery] public string? Ref { get; set; } = null;

    readonly string ActionGetReturn = "Get Return to Supplier";
    bool IsLoadingData => AppBusyService.IsBusy(ActionGetReturn);

    bool IsBusy = false;
    bool CanApprove;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);
        if (firstRender)
        {
            AppBusyService.SetBusy(ActionGetReturn, true);
            await InvokeAsync(StateHasChanged);
            await LoadDataAsync();
        }
    }

    async Task LoadDataAsync()
    {
        var action =  await AppActionFactory.RunLoadingAsync(async () =>
        {
            AppBusyService.SetBusy(ActionGetReturn, true); 

            if (Ref is null) throw new Exception("Please select a Return to Supplier");


            return await returnHandler.GetReturnAsync(Ref);

        }, ActionGetReturn);

        action.OnFailure(async(ex) =>
        {
            await Task.Delay(120);
            NavManager.NavigateTo(SupplierReturnRoutes.INDEX);
        });

        action.OnSuccess(async (response) =>
        {
            response.Adapt(FormData);
            CanApprove = authService.IsAuthenticated() && (await authorizationService.AuthorizeAsync(
                authService.CurrentUser, null, "permission.OSRN.APPROVE")).Succeeded;
            await InvokeAsync(StateHasChanged);
        });
    }

    async Task SubmitForApproval()
    {
        if (IsBusy) return;
        IsBusy = true;
        await InvokeAsync(StateHasChanged);
        try
        {
            var action = await AppActionFactory.RunConfirmedAsync(async () =>
            {
                busyDialogService.Show("Submit Supplier Return for Approval");
                try
                {
                    await returnHandler.SubmitSupplierReturnForApproval(FormData);
                }
                finally
                {
                    busyDialogService.Hide();
                }
            }, "Submit Supplier Return for Approval");

            action.OnSuccess(() =>
            {
                NavManager.NavigateTo(NavManager.Uri, true);
                return Task.CompletedTask;
            });

            action.OnFailure((ex) =>
            {
                if (ex is null) return Task.CompletedTask;

                ToastService.Error($"{ex.Message} (TALAVERA.WMS v{Footer.WebVersion})");
                return Task.CompletedTask;
            });
        }
        finally
        {
            IsBusy = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    async Task Approve(SupplierReturnVM _)
    {
        if (!CanApprove || FormData.Id is not int recordId || !FormData.IsSubmittedForApprovals)
            return;

        IsBusy = true;
        await InvokeAsync(StateHasChanged);
        try
        {
            var action = await AppActionFactory.RunConfirmedAsync(async () =>
            {
                await returnHandler.ApproveSupplierReturnAsync(recordId);
            }, "Approve Return to Supplier");

            action.OnSuccess(() =>
            {
                NavManager.NavigateTo(NavManager.Uri, true);
                return Task.CompletedTask;
            });
            action.OnFailure(ex =>
            {
                if (ex is not null) ToastService.Error($"{ex.Message} (TALAVERA.WMS v{Footer.WebVersion})");
                return Task.CompletedTask;
            });
        }
        finally
        {
            IsBusy = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    async Task Return(SupplierReturnVM _)
    {
        NavManager.NavigateTo(SupplierReturnRoutes.INDEX);
    }

    async Task Edit(SupplierReturnVM sr)
    {
        await Task.Delay(50);
        NavManager.NavigateTo(SupplierReturnRoutes.UPDATE + $"?ref={sr.ReferenceNumber}");
    }
    protected override Task InitializeEditing()
    {
        throw new NotImplementedException();
    }

    protected override Task CancelEditing()
    {
        throw new NotImplementedException();
    }

    protected override Task HandleSubmit()
    {
        throw new NotImplementedException();
    }
}
