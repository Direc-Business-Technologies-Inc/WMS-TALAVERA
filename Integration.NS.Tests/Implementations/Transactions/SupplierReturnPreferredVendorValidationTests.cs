using Application.DataTransferObjects.Others;
using Application.DataTransferObjects.Others.NS;
using Application.DataTransferObjects.Transactions.SupplierReturn;
using Integration.NS.DataTransferObjects.Others;
using Integration.NS.DataTransferObjects.SupplierReturn;
using Integration.NS.Implementations.Others;
using Integration.NS.Implementations.Transactions;
using Integration.NS.Helpers;
using Integration.NS.Services;
using Integration.NS.Tests.Fakes;
using Microsoft.AspNetCore.Http;
using Shared.Entities;
using Shared.Libraries.Utilities;
using Xunit;

namespace Integration.NS.Tests.Implementations.Transactions;

public class SupplierReturnPreferredVendorValidationTests
{
    private static (SupplierReturnIntegration Sut, RestCapturingNetSuiteClient Client) Create(
        int? preferredVendorId = 42,
        int locationSubsidiaryId = 7,
        int? poLineVendorId = 42,
        int? poHeaderVendorId = 42,
        int? poHeaderSubsidiaryId = 7)
    {
        var client = new RestCapturingNetSuiteClient
        {
            WriteResponse = System.Text.Json.JsonSerializer.SerializeToElement(new { success = true, id = 123 }),
            CreationLocation = "/record/v1/vendorReturnAuthorization/123"
        };
        client.QueryItems.Add(new CreatorDepartmentResolver.EmployeeDepartment { DepartmentId = 17 });
        client.OnQuery = (query, type) =>
        {
            if (type == typeof(SupplierReturnIntegration.ApprovalEligibility))
            {
                var isCreation = client.Writes.Any(write => write.Method == HttpMethod.Post);
                var draftPatchCount = client.Writes.Count(write => write.Method == HttpMethod.Patch);
                var draftPersisted = isCreation && draftPatchCount >= 2;
                return new NetSuiteResponse<SupplierReturnIntegration.ApprovalEligibility>
                {
                    items = [new()
                    {
                        Id = 123,
                        PurchaseCategory = "Trade",
                        ReturnCategory = "Good Order",
                        NativeStatus = isCreation ? "B" : "A",
                        CustomApprovalStatusId = isCreation
                            ? draftPersisted ? NetSuiteApprovalStatus.Draft : NetSuiteApprovalStatus.Approved
                            : 25,
                        SubmittedForApproval = isCreation && !draftPersisted ? "T" : "F",
                        NextApproverRole = "Area Manager"
                    }]
                };
            }
            if (type == typeof(SupplierReturnPreferredVendorLineNSDTO))
            {
                return new NetSuiteResponse<SupplierReturnPreferredVendorLineNSDTO>
                {
                    items =
                    [
                        new SupplierReturnPreferredVendorLineNSDTO
                        {
                            ItemId = 101,
                            ItemCode = "ITEM-101",
                            LineNumber = 4,
                            LocationId = 5,
                            VendorId = poLineVendorId,
                            PurchaseOrderVendorId = poHeaderVendorId,
                            PurchaseOrderSubsidiaryId = poHeaderSubsidiaryId
                        }
                    ],
                    totalResults = 1
                };
            }

            if (type == typeof(ItemsNSDTO))
            {
                var item = query.Contains("aggregateitemlocation", StringComparison.OrdinalIgnoreCase)
                    ? new ItemsNSDTO { Id = 101, QuantityOnHand = 5 }
                    : new ItemsNSDTO
                {
                    Id = 101,
                    PreferredVendorId = preferredVendorId,
                    SubsidiaryId = locationSubsidiaryId
                };
                return new NetSuiteResponse<ItemsNSDTO> { items = [item], totalResults = 1 };
            }

            return null;
        };
        var sut = new SupplierReturnIntegration(client, new HttpContextAccessor(), new SuiteQLQueryBuilderFactoryService());
        return (sut, client);
    }

    private static SupplierReturnDTO SampleReturn(int? lineVendorId = 42) => new()
    {
        Id = 123,
        PreparedById = 77,
        Vendor = new VendorDTO { Id = 42 },
        Subsidiary = new SubsidiaryDTO { Id = 7 },
        Location = new LocationDTO { Id = 5 },
        Lines =
        [
            new SupplierReturnLineDTO
            {
                ItemId = 101,
                ItemCode = "ITEM-101",
                LineNumber = 1,
                Vendor = lineVendorId.HasValue ? new VendorDTO { Id = lineVendorId.Value } : null,
                QuantityAlloted = 1
            }
        ]
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Create_rejects_zero_quantity_lines_before_contacting_netsuite(bool fromPurchaseOrder)
    {
        var (sut, client) = Create();
        var data = SampleReturn();
        if (fromPurchaseOrder) data.SourcePO = 123;
        data.Lines = [data.Lines.First(), new SupplierReturnLineDTO
        {
            ItemId = 101, ItemCode = "ITEM-101", LineNumber = 2, QuantityAlloted = 0
        }];

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.CreateSupplierReturn(data));

        Assert.Contains("line(s): 2", error.Message);
        Assert.Empty(client.Writes);
        Assert.Empty(client.Queries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Create_rejects_empty_line_list_before_contacting_netsuite(bool fromPurchaseOrder)
    {
        var (sut, client) = Create();
        var data = SampleReturn();
        if (fromPurchaseOrder) data.SourcePO = 123;
        data.Lines = [];

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.CreateSupplierReturn(data));

        Assert.Contains("Add at least one RTS line", error.Message);
        Assert.Empty(client.Writes);
        Assert.Empty(client.Queries);
    }

    [Fact]
    public async Task Create_rejects_item_with_a_different_preferred_vendor_before_posting()
    {
        var (sut, client) = Create(preferredVendorId: 99);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.CreateSupplierReturn(SampleReturn()));

        Assert.Contains("item preferred vendor 99 does not match selected header vendor 42", error.Message);
        Assert.Empty(client.Writes);
        Assert.Contains(client.Queries, query => query.Contains("itemvendor")
            && query.Contains("iv.subsidiary = (SELECT l.subsidiary FROM location l WHERE l.id = 5)")
            && query.Contains("item.id IN"));
    }

    [Fact]
    public async Task Create_rejects_line_vendor_that_differs_from_the_selected_header_vendor()
    {
        var (sut, client) = Create();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.CreateSupplierReturn(SampleReturn(lineVendorId: 99)));

        Assert.Contains("RTS line vendor 99 does not match selected header vendor 42", error.Message);
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task Direct_standard_create_rejects_invalid_items_before_posting()
    {
        var (sut, client) = Create(preferredVendorId: 99);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.CreateNewSupplierReturn(SampleReturn()));

        Assert.Contains("item preferred vendor 99 does not match selected header vendor 42", error.Message);
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task Create_rejects_when_warehouse_and_selected_subsidiary_do_not_match()
    {
        var (sut, client) = Create(locationSubsidiaryId: 8);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.CreateSupplierReturn(SampleReturn()));

        Assert.Contains("location 5 resolves to subsidiary 8, not selected subsidiary 7", error.Message);
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task Create_allows_a_line_when_header_line_and_master_preferred_vendors_match()
    {
        var (sut, client) = Create();

        await sut.CreateSupplierReturn(SampleReturn());

        AssertCreationLeavesReturnInDraft(client);
        Assert.Contains("custcol_dbti_vendor", client.Writes[0].Body);
    }

    [Fact]
    public async Task Create_fails_when_netSuite_does_not_return_the_created_record_location()
    {
        var (sut, client) = Create();
        client.CreationLocation = null;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.CreateSupplierReturn(SampleReturn()));

        Assert.Contains("valid record location", error.Message);
        Assert.Single(client.Writes);
    }

    [Fact]
    public async Task PO_transform_validates_actual_purchase_order_lines_before_posting()
    {
        var (sut, client) = Create(preferredVendorId: 99);
        var data = SampleReturn();
        data.SourcePO = 456;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.CreateSupplierReturnFromPurchaseOrder(data));

        Assert.Contains("item preferred vendor 99 does not match selected header vendor 42", error.Message);
        Assert.Empty(client.Writes);
        Assert.Contains(client.Queries, query => query.Contains("t.id = 456") && query.Contains("purchaseorder"));
    }

    [Fact]
    public async Task PO_transform_rejects_header_vendor_that_differs_from_the_actual_purchase_order()
    {
        var (sut, client) = Create(poHeaderVendorId: 99);
        var data = SampleReturn();
        data.SourcePO = 456;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.CreateSupplierReturnFromPurchaseOrder(data));

        Assert.Contains("does not match the source purchase order", error.Message);
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task PO_transform_posts_when_actual_header_and_item_preferred_vendors_match()
    {
        var (sut, client) = Create();
        var data = SampleReturn();
        data.SourcePO = 456;

        await sut.CreateSupplierReturnFromPurchaseOrder(data);

        AssertCreationLeavesReturnInDraft(client);
        Assert.Contains(client.Queries, query => query.Contains("t.id = 456") && query.Contains("purchaseorder"));
    }

    private static void AssertCreationLeavesReturnInDraft(RestCapturingNetSuiteClient client)
    {
        Assert.Equal(3, client.Writes.Count);
        Assert.Equal(HttpMethod.Post, client.Writes[0].Method);
        Assert.Equal(HttpMethod.Patch, client.Writes[1].Method);
        Assert.Equal(HttpMethod.Patch, client.Writes[2].Method);
        Assert.EndsWith("/record/v1/vendorReturnAuthorization/123", client.Writes[1].Url);
        Assert.EndsWith("/record/v1/vendorReturnAuthorization/123", client.Writes[2].Url);

        using var creation = System.Text.Json.JsonDocument.Parse(client.Writes[0].Body!);
        Assert.Equal("A", creation.RootElement.GetProperty("orderStatus").GetString());
        foreach (var write in client.Writes)
        {
            using var body = System.Text.Json.JsonDocument.Parse(write.Body!);
            Assert.Equal(NetSuiteApprovalStatus.Draft,
                body.RootElement.GetProperty("custbody_dbti_custom_approval_status").GetInt32());
            Assert.False(body.RootElement.GetProperty("custbody_dbti_submitted_for_approval").GetBoolean());
            if (write.Method == HttpMethod.Patch)
                Assert.False(body.RootElement.TryGetProperty("orderStatus", out _));
        }
    }

    [Fact]
    public async Task Approval_rejects_item_without_a_preferred_vendor_before_patching()
    {
        var (sut, client) = Create(preferredVendorId: null);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.SubmitSupplierReturnForApproval(SampleReturn()));

        Assert.Contains("item has no preferred vendor for location 5's subsidiary", error.Message);
        Assert.DoesNotContain("RTS line vendor is missing", error.Message);
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task Approval_allows_missing_transaction_line_vendor_when_item_master_vendor_matches()
    {
        var (sut, client) = Create();

        var data = SampleReturn(lineVendorId: null);
        data.Id = 123;
        await sut.SubmitSupplierReturnForApproval(data);

        Assert.Single(client.Writes);
        Assert.Contains("custbody_dbti_submitted_for_approval", client.LastBody);
    }

    [Fact]
    public async Task Approve_sets_the_custom_approval_list_value_for_submitted_accessible_RTS()
    {
        var client = new RestCapturingNetSuiteClient
        {
            WriteResponse = System.Text.Json.JsonSerializer.SerializeToElement(new { success = true, id = 123 })
        };
        client.QueryItems.Add(new SupplierReturnIntegration.ApprovalEligibility
        {
            Id = 123, PurchaseCategory = "Trade", ReturnCategory = "Bad Order", NativeStatus = "B"
        });
        client.QueryItems.Add(new SupplierReturnApprovalStateNSDTO
        {
            Id = 123,
            SubsidiaryId = 7,
            SubmittedForApprovals = "T",
            ApprovalStatusId = 3
        });
        var sut = new SupplierReturnIntegration(client, new HttpContextAccessor(), new SuiteQLQueryBuilderFactoryService());

        await sut.ApproveSupplierReturnAsync(123, [7]);

        Assert.Single(client.Writes);
        using var nativePayload = System.Text.Json.JsonDocument.Parse(client.Writes[0].Body!);
        Assert.Equal("B", nativePayload.RootElement.GetProperty("values").GetProperty("orderstatus").GetString());
        Assert.Equal("vendorreturnauthorization", nativePayload.RootElement.GetProperty("type").GetString());
        Assert.Equal("123", nativePayload.RootElement.GetProperty("id").GetString());
        Assert.Equal(HttpMethod.Put, client.LastMethod);
        Assert.Contains("?script=1848&deploy=1", client.LastUrl);
        Assert.Contains("custbody_dbti_custom_approval_status", client.LastBody);
        Assert.Contains("4", client.LastBody);
        Assert.Contains(client.Queries, query => query.Contains("custbody_dbti_submitted_for_approval")
            && query.Contains("t.subsidiary IN (7)"));
    }

    [Theory]
    [InlineData("Trade", "Bad Order", true)]
    [InlineData("Trade", "Good Order", false)]
    [InlineData("Trade", "Pull-out Items", false)]
    [InlineData("Non-trade", "Bad Order", true)]
    [InlineData("Non-trade", "Good Order", true)]
    [InlineData("Non-trade", null, true)]
    [InlineData(null, "Bad Order", false)]
    [InlineData("Trade", null, false)]
    public async Task Submit_uses_restlet_only_for_eligible_categories(string? purchase, string? returns, bool eligible)
    {
        var (sut, client) = Create();
        var queryFixture = client.OnQuery;
        client.OnQuery = (query, type) => type == typeof(SupplierReturnIntegration.ApprovalEligibility)
            ? new NetSuiteResponse<SupplierReturnIntegration.ApprovalEligibility>
            {
                items = [new() { Id = 123, PurchaseCategory = purchase, ReturnCategory = returns,
                    NativeStatus = eligible && client.Writes.Count > 0 ? "B" : "A", CustomApprovalStatusId = 25, NextApproverRole = "Area Manager" }]
            } : queryFixture!(query, type);
        client.WriteResponse = System.Text.Json.JsonSerializer.SerializeToElement(new { success = true, id = 123 });
        var data = SampleReturn();
        data.Id = 123;

        await sut.SubmitSupplierReturnForApproval(data);

        Assert.Single(client.Writes);
        Assert.Equal(eligible ? HttpMethod.Put : HttpMethod.Patch, client.LastMethod);
        if (!eligible)
        {
            Assert.EndsWith("/record/v1/vendorReturnAuthorization/123", client.LastUrl);
            using var pendingPayload = System.Text.Json.JsonDocument.Parse(client.LastBody!);
            Assert.False(pendingPayload.RootElement.TryGetProperty("orderstatus", out _));
            Assert.True(pendingPayload.RootElement.GetProperty("custbody_dbti_submitted_for_approval").GetBoolean());
            Assert.Equal(25, pendingPayload.RootElement.GetProperty("custbody_dbti_custom_approval_status").GetInt32());
        }
        else
            Assert.Contains("?script=1848&deploy=1", client.LastUrl);
    }

    [Theory]
    [InlineData(false, 123)]
    [InlineData(true, 999)]
    public async Task Submit_rejects_unsuccessful_or_wrong_record_restlet_response(bool success, int id)
    {
        var (sut, client) = Create();
        var queryFixture = client.OnQuery;
        client.OnQuery = (query, type) => type == typeof(SupplierReturnIntegration.ApprovalEligibility)
            ? new NetSuiteResponse<SupplierReturnIntegration.ApprovalEligibility>
            {
                items = [new() { Id = 123, PurchaseCategory = "Trade", ReturnCategory = "Bad Order", NativeStatus = "A" }]
            } : queryFixture!(query, type);
        client.WriteResponse = System.Text.Json.JsonSerializer.SerializeToElement(new { success, id });
        var data = SampleReturn();
        data.Id = 123;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.SubmitSupplierReturnForApproval(data));

        Assert.Contains("did not confirm", error.Message);
        Assert.Single(client.Writes);
    }

    [Theory]
    [InlineData("Warehouse Manager", 19)]
    [InlineData("Area Manager", 25)]
    [InlineData(" area manager ", 25)]
    public async Task Ineligible_submission_patches_role_based_pending_status(string role, int statusId)
    {
        var (sut, client) = Create();
        var original = client.OnQuery;
        client.OnQuery = (query, type) => type == typeof(SupplierReturnIntegration.ApprovalEligibility)
            ? new NetSuiteResponse<SupplierReturnIntegration.ApprovalEligibility>
            {
                items = [new() { Id = 123, PurchaseCategory = "Trade", ReturnCategory = "Pull-out Items",
                    NativeStatus = "A", CustomApprovalStatusId = statusId, NextApproverRole = role }]
            } : original!(query, type);
        var data = SampleReturn();
        data.Id = 123;

        await sut.SubmitSupplierReturnForApproval(data);

        Assert.Single(client.Writes);
        Assert.Equal(HttpMethod.Patch, client.LastMethod);
        using var body = System.Text.Json.JsonDocument.Parse(client.LastBody!);
        Assert.True(body.RootElement.GetProperty("custbody_dbti_submitted_for_approval").GetBoolean());
        Assert.Equal(statusId, body.RootElement.GetProperty("custbody_dbti_custom_approval_status").GetInt32());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Category Manager")]
    public async Task Ineligible_submission_rejects_unmapped_next_approver_without_writing(string? role)
    {
        var (sut, client) = Create();
        var original = client.OnQuery;
        client.OnQuery = (query, type) => type == typeof(SupplierReturnIntegration.ApprovalEligibility)
            ? new NetSuiteResponse<SupplierReturnIntegration.ApprovalEligibility>
            {
                items = [new() { Id = 123, PurchaseCategory = "Trade", ReturnCategory = "Pull-out Items",
                    NativeStatus = "A", NextApproverRole = role }]
            } : original!(query, type);
        var data = SampleReturn();
        data.Id = 123;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.SubmitSupplierReturnForApproval(data));

        Assert.Contains("Next Approver Role", error.Message);
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task Grid_includes_nontrade_independently_of_the_existing_subcategory_whitelist()
    {
        var client = new RestCapturingNetSuiteClient();
        var sut = new SupplierReturnIntegration(client, new HttpContextAccessor(), new SuiteQLQueryBuilderFactoryService());

        await sut.GetReturnsDataGridAsync(new DataGridIntent());

        var query = Assert.Single(client.Queries);
        Assert.Matches(@"(?s)\(.*custbody_dbti_purchase_category = 3.* OR .*custbody_dbti_purchase_subcategory IN.*\)", query);
    }

    [Fact]
    public async Task Ineligible_submission_restores_pending_status_after_workflow_sets_approved()
    {
        var (sut, client) = Create();
        var queryFixture = client.OnQuery;
        client.OnQuery = (query, type) => type == typeof(SupplierReturnIntegration.ApprovalEligibility)
            ? new NetSuiteResponse<SupplierReturnIntegration.ApprovalEligibility>
            {
                items = [new() { Id = 123, PurchaseCategory = "Trade", ReturnCategory = "Good Order",
                    NativeStatus = "A", CustomApprovalStatusId = client.Writes.Count == 0 ? 25 : client.Writes.Count == 1 ? 4 : 25, NextApproverRole = "Area Manager" }]
            } : queryFixture!(query, type);
        var data = SampleReturn();
        data.Id = 123;

        Assert.True(await sut.SubmitSupplierReturnForApproval(data));

        Assert.Equal(2, client.Writes.Count);
        Assert.All(client.Writes, write =>
        {
            Assert.Equal(HttpMethod.Patch, write.Method);
            using var body = System.Text.Json.JsonDocument.Parse(write.Body!);
            Assert.Equal(25, body.RootElement.GetProperty("custbody_dbti_custom_approval_status").GetInt32());
        });
    }

    [Fact]
    public async Task Restlet_success_does_not_count_as_native_approval_when_status_stays_pending()
    {
        var (sut, client) = Create();
        var queryFixture = client.OnQuery;
        client.OnQuery = (query, type) => type == typeof(SupplierReturnIntegration.ApprovalEligibility)
            ? new NetSuiteResponse<SupplierReturnIntegration.ApprovalEligibility>
            {
                items = [new() { Id = 123, PurchaseCategory = "Trade", ReturnCategory = "Bad Order", NativeStatus = "A" }]
            } : queryFixture!(query, type);
        client.WriteResponse = System.Text.Json.JsonSerializer.SerializeToElement(new { success = true, id = 123 });
        var data = SampleReturn();
        data.Id = 123;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.SubmitSupplierReturnForApproval(data));

        Assert.Contains("native status is A", error.Message);
        Assert.Contains("submitFields", error.Message);
        Assert.Single(client.Writes); // Read-back retries never repeat the PUT.
    }

    [Fact]
    public async Task Approve_rejects_unsubmitted_RTS_without_patching()
    {
        var client = new RestCapturingNetSuiteClient();
        client.QueryItems.Add(new SupplierReturnApprovalStateNSDTO
        {
            Id = 123,
            SubsidiaryId = 7,
            SubmittedForApprovals = "F",
            ApprovalStatusId = 3
        });
        var sut = new SupplierReturnIntegration(client, new HttpContextAccessor(), new SuiteQLQueryBuilderFactoryService());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ApproveSupplierReturnAsync(123, [7]));

        Assert.Contains("Submit this RTS for approval", error.Message);
        Assert.Empty(client.Writes);
    }

    [Fact]
    public async Task Update_backfills_missing_transaction_line_vendor_from_header_after_validation()
    {
        var (sut, client) = Create();
        var data = SampleReturn(lineVendorId: null);
        data.Id = 123;

        await sut.UpdateSupplierReturn(data);

        Assert.Single(client.Writes);
        Assert.Contains("custcol_dbti_vendor", client.LastBody);
        Assert.Contains("42", client.LastBody);
    }

    [Fact]
    public async Task Item_picker_filter_resolves_to_the_preferred_vendor_column()
    {
        var client = new CapturingNetSuiteClient();
        var sut = new ItemsIntegration(client, new SuiteQLQueryBuilderFactoryService());
        var intent = new DataGridIntent
        {
            Filters = [DataGridFilterUtilities.Equal(nameof(ItemsDTO.PreferredVendorId), 42)],
            Take = 20
        };

        await sut.GetItemsByLocationDataGridAsync(intent, location: 5, subsidiary: 7);

        Assert.Contains(client.Queries, query => query.Contains("pv.vendor = 42"));
    }
}
