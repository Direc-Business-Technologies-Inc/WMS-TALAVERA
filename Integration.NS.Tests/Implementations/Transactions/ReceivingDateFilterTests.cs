using Integration.NS.Implementations.Transactions;
using Integration.NS.Services;
using Integration.NS.Tests.Fakes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Entities;
using Shared.Libraries.Utilities;
using Xunit;

namespace Integration.NS.Tests.Implementations.Transactions;

public class ReceivingDateFilterTests
{
    [Theory]
    [InlineData("PO", false)]
    [InlineData("PO", true)]
    [InlineData("STR", false)]
    [InlineData("STR", true)]
    public async Task Received_dates_filter_unique_linked_receipt_sources_and_preserve_intent(string source, bool filtered)
    {
        var client = new CapturingNetSuiteClient();
        var sut = new ReceivingIntegration(client,
            new HttpContextAccessor { HttpContext = new DefaultHttpContext() },
            new SuiteQLQueryBuilderFactoryService(), NullLogger<ReceivingIntegration>.Instance);
        var intent = new DataGridIntent { Take = 20 };
        intent.Filters.Add(DataGridFilterUtilities.Equal("IncludeCompletedReceived", true));
        if (filtered)
        {
            intent.Filters.Add(DataGridFilterUtilities.GreaterThanOrEqual("ReceivedDate", new DateTime(2026, 11, 5)));
            intent.Filters.Add(DataGridFilterUtilities.LessThan("ReceivedDate", new DateTime(2026, 11, 6)));
        }

        if (source == "PO") await sut.GetPurchaseOrdersListAsync(intent);
        else await sut.GetTransferOrderListAsync(intent);

        var sql = client.LastQuery!;
        Assert.Equal(1, client.CallCount);
        Assert.DoesNotContain("ReceivedDate", sql);
        Assert.DoesNotContain("EXISTS", sql);
        Assert.Equal(filtered, sql.Contains("SELECT DISTINCT receivedline.createdfrom AS sourceid"));
        if (filtered)
        {
            Assert.Contains("receivedsources.sourceid = t.id", sql);
            Assert.Contains("receivedir.recordtype = 'itemreceipt'", sql);
            Assert.Contains("receivedir.trandate >=", sql);
            Assert.Contains("receivedir.trandate <", sql);
            Assert.Contains("2026-11-05", sql);
            Assert.Contains("2026-11-06", sql);
            Assert.Equal(2, intent.Filters.Count(filter => filter.Property == "ReceivedDate"));
        }
        Assert.Contains(intent.Filters, filter => filter.Property == "IncludeCompletedReceived");
    }
}
