using Application.DataTransferObjects.Others;
using Application.UseCases.Repositories.Bases;
using Domain.Entities.Administration.User.Management;
using Domain.ValueObjects.Others;
using MediatR;

namespace Application.UseCases.Commands.Administration.User;

public record SyncUsersFromNetSuiteCmd(IReadOnlyCollection<EmployeeNsDTO> Employees) : ITransactionalRequest<UserSyncResult>;

public record UserSyncResult(int Updated, int Unchanged, int MissingInNetSuite);

public class SyncUsersFromNetSuiteCmdHandler(IAppReadRepository appReadRepo, IAppCommandRepository appCommandRepo)
    : IRequestHandler<SyncUsersFromNetSuiteCmd, UserSyncResult>
{
    public async Task<UserSyncResult> Handle(SyncUsersFromNetSuiteCmd request, CancellationToken cancellationToken)
    {
        var employees = request.Employees.ToDictionary(employee => employee.NsId);
        var users = await appReadRepo.GetAllAsync<UserDEM>(track: true, local: false);
        if (request.Employees.Count == 0 && users.Any(user => user.EmployeeNs?.NsId is > 0))
            throw new InvalidOperationException("NetSuite returned no employees. No users were synced.");
        int updated = 0, unchanged = 0, missing = 0;

        foreach (var user in users.Where(user => user.EmployeeNs?.NsId is > 0))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!employees.TryGetValue(user.EmployeeNs!.NsId!.Value, out var employee))
            {
                missing++;
                continue;
            }

            var snapshot = new EmployeeNsVO(employee.NsId, employee.EmployeeCode, employee.FirstName,
                employee.LastName, employee.NsDepartmentId, employee.DepartmentName,
                employee.NsSubsidiaryId, employee.SubsidiaryName);

            if (user.EmployeeNs.Equals(snapshot))
            {
                unchanged++;
                continue;
            }

            user.ChangeEmployee(snapshot);
            appCommandRepo.Update(user);
            updated++;
        }

        return new UserSyncResult(updated, unchanged, missing);
    }
}
