using Application.DataTransferObjects.Transactions.InventoryCounting.NS;
using Application.UseCases.Repositories.Bases;
using Application.UseCases.Repositories.Integration.Others;
using MediatR;
using Shared.Libraries.Entities;

namespace Application.UseCases.Commands.Transaction.InventoryCounting.NS;

public record PostInventoryWorksheetCmd(List<InventoryWorksheetLineDTO> Data, int Location, int Subsidiary, int? CreatorEmployeeId = null) : ITransactionalRequest<ApiResult<bool>>;

public class PostInventoryWorksheetCmdHandler(INetSuiteApiClientService netSuiteApiClientService) : IRequestHandler<PostInventoryWorksheetCmd, ApiResult<bool>>
{
    public async Task<ApiResult<bool>> Handle(PostInventoryWorksheetCmd request, CancellationToken cancellationToken)
    {
        try
        {
            bool result = await netSuiteApiClientService.PostInventoryWorksheet(request.Data, request.Location, request.Subsidiary, request.CreatorEmployeeId);

            if (!result)
            {
                return ApiResult<bool>.Failed("Failed to save scanned items to NetSuite.");
            }

            return ApiResult<bool>.Succeeded(true);
        }
        catch (Exception ex)
        {
            return ApiResult<bool>.ServerError(
                $"{ex.Message}"
            );
        }
    }
}