using Integration.NS.Implementations.Transactions;
using Integration.NS.Services;
using Integration.NS.Tests.Fakes;
using Microsoft.AspNetCore.Http;
using Shared.Entities;
using Xunit;

namespace Integration.NS.Tests.Implementations.Transactions;

public class SupplierReturnGridOrderingTests
{
    [Fact]
    public async Task Grid_defaults_to_latest_modified_records_before_document_number()
    {
        var client = new CapturingNetSuiteClient();
        var sut = new SupplierReturnIntegration(
            client,
            new HttpContextAccessor(),
            new SuiteQLQueryBuilderFactoryService());

        await sut.GetReturnsDataGridAsync(new DataGridIntent { Take = 10 });

        Assert.NotNull(client.LastQuery);
        Assert.Contains("ORDER BY t.lastmodifieddate DESC", client.LastQuery);
        Assert.DoesNotContain("ORDER BY t.tranid", client.LastQuery);
    }
}
