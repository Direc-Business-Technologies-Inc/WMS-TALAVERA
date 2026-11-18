using Integration.NS.Implementations.Transactions;
using Integration.NS.Implementations.Transactions.Packing;
using Integration.NS.Services;
using Integration.NS.Tests.Fakes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Entities;
using Shared.Libraries.Utilities;
using System.Security.Claims;
using Xunit;

namespace Integration.NS.Tests.Implementations.Transactions;

public class PrintStatusQueryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Returns_received_date_uses_conditional_unique_source_join_for_rows(bool filtered)
    {
        var client = new CapturingNetSuiteClient();
        var intent = new DataGridIntent { Take = 20 };
        intent.Filters.Add(DataGridFilterUtilities.Equal("IncludeCompletedReceived", true));
        if (filtered)
        {
            intent.Filters.Add(DataGridFilterUtilities.GreaterThanOrEqual("ReturnsReceivedDate", new DateTime(2026, 11, 5)));
            intent.Filters.Add(DataGridFilterUtilities.LessThan("ReturnsReceivedDate", new DateTime(2026, 11, 6)));
        }

        await Receiving(client).GetReturnsListAsync(intent);
        var query = client.LastQuery!;

        Assert.Equal(1, client.CallCount);
        Assert.DoesNotContain("ReturnsReceivedDate", query);
        Assert.DoesNotContain("EXISTS", query);
        Assert.Equal(filtered, query.Contains("SELECT DISTINCT receivedline.createdfrom AS sourceid"));
        if (filtered)
        {
            Assert.Contains("receivedir.recordtype = 'itemreceipt'", query);
            Assert.Contains("receivedline.mainline = 'T'", query);
            Assert.Contains("receivedir.trandate >=", query);
            Assert.Contains("receivedir.trandate <", query);
            Assert.Contains("2026-11-05", query);
            Assert.Contains("2026-11-06", query);
            Assert.DoesNotContain("TO_CHAR(receivedir.trandate", query);
            Assert.Contains("receivedsources.sourceid = t.id", query);
            Assert.Equal(2, intent.Filters.Count(filter => filter.Property == "ReturnsReceivedDate"));
        }
        Assert.Contains(intent.Filters, filter => filter.Property == "IncludeCompletedReceived");
    }

    [Fact]
    public async Task Receiving_item_receipt_rows_project_print_status_without_numeric_print_count()
    {
        var client = new CapturingNetSuiteClient();
        var intent = new DataGridIntent { Take = 20 };
        intent.Filters.Add(DataGridFilterUtilities.Equal("tcf.recordtype", "purchaseorder"));

        await Receiving(client).GetItemReceiptsDatagrid(intent);

        Assert.Contains("CASE WHEN NVL(t.custbody_wms_print_count, 0) >= 1 THEN 'Printed' ELSE 'For Printing' END AS PrintStatus", client.LastQuery);
        Assert.DoesNotContain("t.custbody_wms_print_count AS PrintCount", client.LastQuery);
    }

    [Fact]
    public async Task Packing_fulfillment_rows_project_print_status_without_numeric_print_count()
    {
        var client = new CapturingNetSuiteClient();

        await Packing(client).GetPackedItemFulfillments(new DataGridIntent { Take = 20 });

        Assert.Contains("CASE WHEN NVL(t.custbody_wms_print_count, 0) >= 1 THEN 'Printed' ELSE 'For Printing' END AS PrintStatus", client.LastQuery);
        Assert.DoesNotContain("t.custbody_wms_print_count AS PrintCount", client.LastQuery);
    }

    [Fact]
    public async Task Purchase_order_location_gate_joins_unique_eligible_source_ids()
    {
        var client = new CapturingNetSuiteClient();
        await Receiving(client).GetPurchaseOrdersListAsync(new DataGridIntent());

        Assert.Contains("JOIN (SELECT DISTINCT pol.transaction AS sourceid", client.LastQuery);
        Assert.Contains("po.recordtype = 'purchaseorder'", client.LastQuery);
        Assert.Contains("pol.location IN (11,12)", client.LastQuery);
        Assert.Contains("allowedpo.sourceid = t.id", client.LastQuery);
        Assert.DoesNotContain("JOIN transactionline tl", client.LastQuery);
    }

    [Fact]
    public async Task Receiving_report_all_lookup_includes_completed_PO_STR_and_returns_sources()
    {
        var client = new CapturingNetSuiteClient();
        var intent = new DataGridIntent { Take = 20, Skip = 0 };
        intent.Filters.Add(DataGridFilterUtilities.Equal("IncludeCompletedReceived", true));
        intent.Filters.Add(DataGridFilterUtilities.Equal("tcf.id", 123));

        await Receiving(client).GetItemReceiptsDatagrid(intent);

        Assert.Contains("tcf.status IN ('B', 'D', 'E', 'F', 'G')", client.LastQuery);
        Assert.Contains("tcf.status IN ('F', 'E', 'G')", client.LastQuery);
        Assert.DoesNotContain("IncludeCompletedReceived", client.LastQuery);
    }

    private static HttpContextAccessor Context() => new()
    {
        HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim("com.direcbusiness.wms.nsAllowedLocations", "[11,12]"),
                new Claim("com.direcbusiness.wms.nsAllowedSubsidiaries", "[7]"),
                new Claim("NsSubsidiaryId", "7"),
                new Claim("com.direcbusiness.wms.nsEmployeeId", "99")
            }, "test"))
        }
    };

    private static ReceivingIntegration Receiving(CapturingNetSuiteClient client) => new(
        client, Context(), new SuiteQLQueryBuilderFactoryService(), NullLogger<ReceivingIntegration>.Instance);

    private static ReturnPackingIntegration Packing(CapturingNetSuiteClient client) => new(
        client, Context(), null!, new SuiteQLQueryBuilderFactoryService());
}
