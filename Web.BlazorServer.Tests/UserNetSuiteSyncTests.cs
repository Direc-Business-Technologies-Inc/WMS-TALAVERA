using Application.DataTransferObjects.Others;
using Application.UseCases.Commands.Administration.User;
using Application.UseCases.Repositories.Bases;
using Application.UseCases.Queries.Others;
using Domain.Entities.Administration.User.Management;
using Domain.ValueObjects.Others;
using MediatR;
using NSubstitute;
using Shared.Entities;
using Web.BlazorServer.Handlers.Implementations.Administration.User;
using Xunit;

namespace Web.BlazorServer.Tests;

public class UserNetSuiteSyncTests
{
    private static EmployeeNsDTO Employee(int id, string department = "Old") => new()
    {
        NsId = id, EmployeeCode = $"E{id}", FirstName = "NetSuite", LastName = "User",
        NsDepartmentId = 1, DepartmentName = department, NsSubsidiaryId = 2, SubsidiaryName = "Main"
    };

    private static UserDEM User(int employeeId) => UserDEM.Create(
        new PersonNameVO("WMS", "", "Name"), new EmailVO($"user{employeeId}@example.com"),
        new AccountVO(new UserNameVO($"WMS-{employeeId}"), "stored-password"),
        "WMS", Guid.NewGuid(), employeeNs: new EmployeeNsVO(employeeId, $"E{employeeId}",
            "NetSuite", "User", 1, "Old", 2, "Main"));

    [Fact]
    public async Task Sync_updates_only_changed_employee_snapshots_for_all_linked_users()
    {
        var changed = User(1);
        var unchanged = User(2);
        var missing = User(3);
        missing.Deactivate();
        var reads = Substitute.For<IAppReadRepository>();
        var writes = Substitute.For<IAppCommandRepository>();
        reads.GetAllAsync<UserDEM>(true, false).Returns([changed, unchanged, missing]);

        var result = await new SyncUsersFromNetSuiteCmdHandler(reads, writes).Handle(
            new SyncUsersFromNetSuiteCmd([Employee(1, "New"), Employee(2)]), CancellationToken.None);

        Assert.Equal(new UserSyncResult(1, 1, 1), result);
        Assert.Equal("New", changed.EmployeeNs!.DepartmentName);
        Assert.Equal("stored-password", changed.Account.HashedPassword);
        Assert.Equal("WMS", changed.Name.FirstName);
        Assert.False(missing.Active);
        Assert.Equal("Old", missing.EmployeeNs!.DepartmentName);
        writes.Received(1).Update(changed);
        writes.DidNotReceive().Update(unchanged);
        writes.DidNotReceive().Update(missing);
    }

    [Fact]
    public async Task Sync_rejects_empty_employee_response_when_users_are_linked()
    {
        var reads = Substitute.For<IAppReadRepository>();
        var writes = Substitute.For<IAppCommandRepository>();
        reads.GetAllAsync<UserDEM>(true, false).Returns([User(1)]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new SyncUsersFromNetSuiteCmdHandler(reads, writes).Handle(new SyncUsersFromNetSuiteCmd([]), CancellationToken.None));

        writes.DidNotReceiveWithAnyArgs().Update(default(UserDEM)!);
    }

    [Fact]
    public async Task Sync_fetches_all_employee_pages_before_saving()
    {
        var sender = Substitute.For<ISender>();
        var pages = new List<int>();
        sender.Send(Arg.Any<GetAllEmployeesQry>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            int skip = call.ArgAt<GetAllEmployeesQry>(0).Intent.Skip;
            pages.Add(skip);
            IEnumerable<EmployeeNsDTO> batch = Enumerable.Range(skip + 1, skip == 0 ? 1000 : 1).Select(id => Employee(id));
            return Task.FromResult((batch, 1001));
        });
        sender.Send(Arg.Any<SyncUsersFromNetSuiteCmd>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                Assert.Equal(1001, call.ArgAt<SyncUsersFromNetSuiteCmd>(0).Employees.Count);
                return Task.FromResult(new UserSyncResult(1, 1000, 0));
            });

        var result = await new UserManagementHandler(sender).SyncUsersFromNetSuiteAsync();

        Assert.Equal([0, 1000], pages);
        Assert.Equal(1, result.Updated);
    }

    [Fact]
    public async Task Sync_does_not_write_if_a_NetSuite_page_is_missing()
    {
        var sender = Substitute.For<ISender>();
        sender.Send(Arg.Any<GetAllEmployeesQry>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            int skip = call.ArgAt<GetAllEmployeesQry>(0).Intent.Skip;
            IEnumerable<EmployeeNsDTO> batch = skip == 0
                ? Enumerable.Range(1, 1000).Select(id => Employee(id))
                : [];
            return Task.FromResult((batch, 1001));
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new UserManagementHandler(sender).SyncUsersFromNetSuiteAsync());

        await sender.DidNotReceive().Send(Arg.Any<SyncUsersFromNetSuiteCmd>(), Arg.Any<CancellationToken>());
    }
}
