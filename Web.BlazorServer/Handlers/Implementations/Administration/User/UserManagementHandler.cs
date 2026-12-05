using Application.DataTransferObjects.Administration.User;
using Application.DataTransferObjects.Others;
using Application.UseCases.Commands.Administration.User;
using Application.UseCases.Commands.Transaction.Administration.User;
using Application.UseCases.Queries.Administration.User;
using Application.UseCases.Queries.Others;
using Mapster;
using MediatR;
using Shared.Entities;
using Web.BlazorServer.Handlers.Repositories.Administration.User;
using Web.BlazorServer.ViewModels.Administration.User;
using Web.BlazorServer.ViewModels.Others;

namespace Web.BlazorServer.Handlers.Implementations.Administration.User;

public class UserManagementHandler(
    ISender Sender) 
    : IUserManagementHandler
{
    public async Task<bool> CreateUserAsync(UserVM user)
    {
        var dto = user.Adapt<UserDTO>();

        CreateUserCmd cmd = new(dto);
        await Sender.Send(cmd);

        return true;
    }

    public async Task<(IEnumerable<EmployeeNsVM> data, int count)> GetAllEmployeesAsync(DataGridIntent intent)
    {
        GetAllEmployeesQry qry = new(intent);
        (IEnumerable<EmployeeNsDTO> Data, int Count) = await Sender.Send(qry);
        return (Data.Adapt<IEnumerable<EmployeeNsVM>>(), Count);
    }

    public async Task<(IEnumerable<UserDataGridVM> data, int count)> GetAllUsersAsync(DataGridIntent intent)
    {
        GetAllUsersQry qry = new(intent);
        var dto = await Sender.Send(qry);

        return (dto.Data.Adapt<IEnumerable<UserDataGridVM>>(), dto.Count);
    }

    public async Task<UserVM?> GetUserAsync(Guid reference)
    {
        GetUserQry qry = new(reference);
        var response = await Sender.Send(qry);

        return response.Adapt<UserVM>();
    }

    public async Task<bool> UpdateUserAsync(UserVM user)
    {
        var dto = user.Adapt<UserDTO>();

        UpdateUserCmd cmd = new(dto);
        await Sender.Send(cmd);

        return true;
    }

    public async Task<bool> UpdateUserPasswordAsync(UserPasswordVM user)
    {
        var dto = user.Adapt<UserPasswordDTO>();

        UpdateUserPasswordCmd cmd = new(dto);
        await Sender.Send(cmd);

        return true;
    }

    public async Task<UserSyncResult> SyncUsersFromNetSuiteAsync()
    {
        const int pageSize = 1000;
        var employees = new List<EmployeeNsDTO>();
        int total;

        do
        {
            var (page, count) = await Sender.Send(new GetAllEmployeesQry(new DataGridIntent
            {
                Skip = employees.Count,
                Take = pageSize
            }));
            var batch = page.ToList();
            total = count;

            if (batch.Count == 0 && employees.Count < total)
                throw new InvalidOperationException("NetSuite returned an incomplete employee list. No users were synced.");

            employees.AddRange(batch);
        } while (employees.Count < total);

        return await Sender.Send(new SyncUsersFromNetSuiteCmd(employees));
    }
}
