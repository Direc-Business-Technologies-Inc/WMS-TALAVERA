using Application.UseCases.Repositories.Integration.Others;
using Integration.NS.Services;
using Shared.Libraries.Utilities;

namespace Integration.NS.Helpers;

internal static class CreatorDepartmentResolver
{
    internal sealed class EmployeeDepartment
    {
        public int? DepartmentId { get; set; }
    }

    public static async Task<int> ResolveAsync(int? employeeId, INetSuiteApiClientService netsuiteService,
        SuiteQLQueryBuilderFactoryService builderFactory)
    {
        if (employeeId is null or <= 0)
            throw new InvalidOperationException("The creator does not have a NetSuite employee assigned.");

        var query = builderFactory.Create()
            .Select(("department", nameof(EmployeeDepartment.DepartmentId)))
            .From("employee")
            .WithFilters(DataGridFilterUtilities.Equal("id", employeeId.Value))
            .Build();
        var result = await query.ExecuteWithPaging<EmployeeDepartment>(netsuiteService);
        var departmentId = result.items.FirstOrDefault()?.DepartmentId;
        if (departmentId is null or <= 0)
            throw new InvalidOperationException($"NetSuite employee {employeeId} has no department assigned.");

        return departmentId.Value;
    }

    public static async Task<int> ResolveExistingAsync(int transactionId, INetSuiteApiClientService netsuiteService,
        SuiteQLQueryBuilderFactoryService builderFactory)
    {
        var query = builderFactory.Create()
            .Select(("tl.department", nameof(EmployeeDepartment.DepartmentId)))
            .From("transactionline tl")
            .WithFilters(DataGridFilterUtilities.Equal("tl.transaction", transactionId),
                DataGridFilterUtilities.Equal("tl.mainline", "T"))
            .Build();
        var result = await query.ExecuteWithPaging<EmployeeDepartment>(netsuiteService);
        var departmentId = result.items.FirstOrDefault()?.DepartmentId;
        if (departmentId is null or <= 0)
            throw new InvalidOperationException($"NetSuite transaction {transactionId} has no department assigned.");
        return departmentId.Value;
    }
}
