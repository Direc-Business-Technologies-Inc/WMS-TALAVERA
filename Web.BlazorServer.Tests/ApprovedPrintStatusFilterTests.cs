using Integration.NS.Services;
using Shared.Entities;
using Shared.Libraries.Utilities;
using Web.BlazorServer.Components.Custom;
using Xunit;

namespace Web.BlazorServer.Tests;

public class ApprovedPrintStatusFilterTests
{
    [Theory]
    [InlineData("Transaction", PrintStatus.ForPrinting)]
    [InlineData("Transaction", PrintStatus.Printed)]
    [InlineData("Transaction", PrintStatus.All)]
    [InlineData("Packing", PrintStatus.ForPrinting)]
    [InlineData("Packing", PrintStatus.Printed)]
    [InlineData("Packing", PrintStatus.All)]
    [InlineData("Receiving", PrintStatus.ForPrinting)]
    [InlineData("Receiving", PrintStatus.Printed)]
    [InlineData("Receiving", PrintStatus.All)]
    public void Parent_queries_require_approved_only_for_printing(string kind, PrintStatus status)
    {
        var intent = new DataGridIntent();
        ApplyParent(intent, kind, status);
        var query = Query(intent);

        if (status == PrintStatus.ForPrinting)
        {
            Assert.Contains("t.custbody_dbti_custom_approval_status = 4", query);
            // Approval must be a separate AND gate, including the no-child branch.
            Assert.Contains(intent.Filters, f => f.Property == "t.custbody_dbti_custom_approval_status" && f.Filters.Count == 0);
            Assert.Equal(2, intent.Filters.Count);
        }
        else
            Assert.DoesNotContain("custbody_dbti_custom_approval_status", query);
    }

    [Theory]
    [InlineData("STR", true)]
    [InlineData("RETURNS", true)]
    [InlineData("VRA", true)]
    [InlineData("PO", false)]
    [InlineData("STR", false)]
    [InlineData("RETURNS", false)]
    public void Child_queries_check_parent_approval_and_preserve_printed_and_all_views(string source, bool packing)
    {
        foreach (var status in new[] { PrintStatus.ForPrinting, PrintStatus.Printed, PrintStatus.All })
        {
            var intent = new DataGridIntent();
            if (packing)
                PackingFulfillmentPrintStatusFilter.ApplyToFulfillments(intent, status, source, 7);
            else
                ReceivingReceiptPrintStatusFilter.ApplyToReceipts(intent, status, source);
            var query = Query(intent);

            Assert.DoesNotContain("t.custbody_dbti_custom_approval_status", query);
            if (status == PrintStatus.ForPrinting)
            {
                Assert.Contains("tcf.custbody_dbti_custom_approval_status = 4", query);
                Assert.Matches(@"t\.custbody_wms_print_count IS NULL\s+OR t\.custbody_wms_print_count <= 0", query);
            }
            else
            {
                Assert.DoesNotContain("custbody_dbti_custom_approval_status", query);
                if (status == PrintStatus.Printed)
                    Assert.Contains("t.custbody_wms_print_count >= 1", query);
            }
        }
    }

    [Fact]
    public void Packing_STR_all_label_picker_includes_received_transfer_statuses()
    {
        var intent = new DataGridIntent();
        PackingFulfillmentPrintStatusFilter.ApplyToFulfillments(intent, PrintStatus.All, "STR", 7);

        Assert.Contains("tcf.status IN ('B', 'D', 'E', 'F', 'G')", Query(intent));
    }

    [Theory]
    [InlineData(PrintStatus.ForPrinting, "tt.custrecord_trt_print_count IS NULL", "tt.custrecord_trt_print_count <= 0")]
    [InlineData(PrintStatus.Printed, "tt.custrecord_trt_print_count >= 1", null)]
    [InlineData(PrintStatus.All, null, null)]
    public void Trip_ticket_status_tabs_keep_the_existing_print_marker_conditions(
        PrintStatus status, string? firstCondition, string? secondCondition)
    {
        var intent = new DataGridIntent();
        TripTicketPrintStatusFilter.Apply(intent, status);
        var query = new SuiteQLQueryBuilder()
            .From("customrecord_dbti_trip_ticket tt")
            .WithDatagridIntent(intent)
            .Build().Query;

        if (firstCondition is null)
            Assert.DoesNotContain("custrecord_trt_print_count", query);
        else
            Assert.Contains(firstCondition, query);
        if (secondCondition is not null)
            Assert.Contains(secondCondition, query);
    }

    [Theory]
    [InlineData("Receiving", "PO", "('B', 'D', 'E')")]
    [InlineData("Receiving", "STR", "('E', 'F')")]
    [InlineData("Packing", "STR", "('B', 'D', 'E')")]
    [InlineData("Packing", "VRA", "('B', 'E')")]
    public void Zero_child_branch_remains_limited_to_open_statuses(
        string kind, string source, string openStatuses)
    {
        var intent = new DataGridIntent();
        if (kind == "Receiving") ReceivingReceiptPrintStatusFilter.ApplyToTransactions(intent, PrintStatus.ForPrinting, source);
        else PackingFulfillmentPrintStatusFilter.Apply(intent, PrintStatus.ForPrinting, source);

        var query = Query(intent);
        Assert.Contains($"t.status IN {openStatuses}", query);
        Assert.Contains($"{(kind == "Receiving" ? "ircount" : "ifprint")}.forprintingcount > 0", query);
        Assert.Contains($"{(kind == "Receiving" ? "ircount" : "ifprint")}.printedcount = 0", query);
        Assert.Equal(2, intent.Filters.Count);

        var printedIntent = new DataGridIntent();
        if (kind == "Receiving") ReceivingReceiptPrintStatusFilter.ApplyToTransactions(printedIntent, PrintStatus.Printed, source);
        else PackingFulfillmentPrintStatusFilter.Apply(printedIntent, PrintStatus.Printed, source);
        Assert.DoesNotContain("t.status IN", Query(printedIntent));
        Assert.Contains("printedcount > 0", Query(printedIntent));
    }

    [Theory]
    [InlineData("PO", false, "('B', 'D', 'E', 'F', 'G')")]
    [InlineData("STR", false, "('E', 'F', 'G')")]
    [InlineData("STR", true, "('B', 'D', 'E', 'F', 'G')")]
    [InlineData("VRA", true, "('B', 'E', 'F', 'G')")]
    public void Child_print_filters_include_all_source_statuses(string source, bool packing, string statuses)
    {
        var intent = new DataGridIntent();
        if (packing) PackingFulfillmentPrintStatusFilter.ApplyToFulfillments(intent, PrintStatus.All, source, 7);
        else ReceivingReceiptPrintStatusFilter.ApplyToReceipts(intent, PrintStatus.All, source);
        Assert.Contains($"tcf.status IN {statuses}", Query(intent));
    }

    [Fact]
    public void RTS_for_printing_includes_approved_and_pending_approval_statuses()
    {
        var intent = new DataGridIntent();
        PrintStatusFilter.Apply(intent, PrintStatus.ForPrinting,
            printableApprovalStatuses:
            [
                NetSuiteApprovalStatus.PendingWarehouseManagerApproval,
                NetSuiteApprovalStatus.PendingAreaManagerApproval,
                NetSuiteApprovalStatus.Approved
            ]);

        var query = Query(intent);
        Assert.Contains("t.custbody_dbti_custom_approval_status IN", query);
        Assert.Contains("'19'", query);
        Assert.Contains("'25'", query);
        Assert.Contains("'4'", query);
        Assert.Contains("t.custbody_wms_print_count IS NULL", query);
    }

    [Theory]
    [InlineData("Transaction")]
    [InlineData("Packing")]
    [InlineData("Receiving")]
    public void Reusing_an_intent_does_not_leave_approval_restriction_on_other_tabs(string kind)
    {
        var intent = new DataGridIntent();
        ApplyParent(intent, kind, PrintStatus.ForPrinting);
        ApplyParent(intent, kind, PrintStatus.ForPrinting);
        Assert.Single(intent.Filters, f => f.Property == "t.custbody_dbti_custom_approval_status");

        ApplyParent(intent, kind, PrintStatus.Printed);
        Assert.DoesNotContain("custbody_dbti_custom_approval_status", Query(intent));
        ApplyParent(intent, kind, PrintStatus.All);
        Assert.DoesNotContain("custbody_dbti_custom_approval_status", Query(intent));
    }

    private static void ApplyParent(DataGridIntent intent, string kind, PrintStatus status)
    {
        if (kind == "Packing") PackingFulfillmentPrintStatusFilter.Apply(intent, status);
        else if (kind == "Receiving") ReceivingReceiptPrintStatusFilter.ApplyToTransactions(intent, status);
        else PrintStatusFilter.Apply(intent, status);
    }

    private static string Query(DataGridIntent intent) => new SuiteQLQueryBuilder()
        .From("transaction t")
        .WithDatagridIntent(intent, new()
        {
            ["ForPrintingIFCount"] = "ifprint.forprintingcount",
            ["PrintedIFCount"] = "ifprint.printedcount",
            ["PendingPackLinesCount"] = "openpk.packtran",
            ["ForPrintingIRCount"] = "ircount.forprintingcount",
            ["PrintedIRCount"] = "ircount.printedcount"
        })
        .Build().Query;
}
