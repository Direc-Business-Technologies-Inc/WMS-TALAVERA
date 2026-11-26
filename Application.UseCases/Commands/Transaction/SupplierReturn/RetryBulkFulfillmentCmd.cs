using Application.UseCases.Repositories.Integration.Transaction.SupplierReturn;
using MediatR;

namespace Application.UseCases.Commands.Transaction.SupplierReturn;

public record RetryBulkFulfillmentCmd(int BulkId, IReadOnlyList<int> AllowedSubsidiaries) : IRequest<bool>;

public class RetryBulkFulfillmentCmdHandler(ISupplierReturnIntegration integration) : IRequestHandler<RetryBulkFulfillmentCmd, bool>
{
    public Task<bool> Handle(RetryBulkFulfillmentCmd request, CancellationToken ct) =>
        integration.RetryBulkFulfillmentAsync(request.BulkId, request.AllowedSubsidiaries, ct);
}
