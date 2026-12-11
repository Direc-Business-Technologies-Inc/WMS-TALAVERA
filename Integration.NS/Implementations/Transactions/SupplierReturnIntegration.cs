using Application.DataTransferObjects.Others.NS;
using Application.DataTransferObjects.Transactions.Receiving;
using Application.DataTransferObjects.Transactions.StockTransferRequest;
using Application.DataTransferObjects.Transactions.SupplierReturn;
using Application.UseCases.Repositories.Integration.Others;
using Application.UseCases.Repositories.Integration.Transaction.SupplierReturn;
using Integration.NS.DataTransferObjects.Others;
using Integration.NS.DataTransferObjects.StockTransferRequest;
using Integration.NS.DataTransferObjects.SupplierReturn;
using Integration.NS.Helpers;
using Integration.NS.Services;
using Mapster;
using Microsoft.AspNetCore.Http;
using Shared.Entities;
using Shared.Libraries.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Integration.NS.Implementations.Transactions;

public partial class SupplierReturnIntegration(
    INetSuiteApiClientService netsuiteService,
    IHttpContextAccessor httpContextAccessor,
    SuiteQLQueryBuilderFactoryService builderFactory
    ) : ISupplierReturnIntegration
{
    public async Task<SupplierReturnDTO?> GetReturnAsync(string referenceNumber)
    {
        var query = builderFactory.Create()
                .Select(
                    ("BUILTIN.DF(t.entity)", nameof(SupplierReturnNSDTO.VendorName)),
                    ("t.id", nameof(SupplierReturnNSDTO.Id)),
                    ("t.entity", nameof(SupplierReturnNSDTO.VendorId)),
                    ("BUILTIN.DF(t.custbody_dbti_return_category)", nameof(SupplierReturnNSDTO.CategoryName)),
                    ("t.custbody_dbti_return_category", nameof(SupplierReturnNSDTO.CategoryId)),
                    ("t.tranid", nameof(SupplierReturnNSDTO.ReferenceNumber)),
                    ("ml.location", nameof(SupplierReturnNSDTO.LocationId)),
                    ("t.subsidiary", nameof(SupplierReturnNSDTO.SubsidiaryId)),
                    ("BUILTIN.DF(t.subsidiary)", nameof(SupplierReturnNSDTO.SubsidiaryName)),
                    ("BUILTIN.DF(ml.location)", nameof(SupplierReturnNSDTO.LocationName)),
                    ("t.memo", nameof(SupplierReturnNSDTO.Memo)),
                    ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(SupplierReturnNSDTO.Date)),
                    ("s.name", nameof(SupplierReturnNSDTO.StatusName)),
                    ("s.id", nameof(SupplierReturnNSDTO.StatusId)),
                    ("t.custbody_dbti_submitted_for_approval", nameof(SupplierReturnNSDTO.SubmittedForApprovals)),
                    ("t.custbody_dbti_purchase_category", nameof(SupplierReturnNSDTO.PurchaseCategoryId)),
                    ("BUILTIN.DF(t.custbody_dbti_purchase_category)", nameof(SupplierReturnNSDTO.PurchaseCategoryName)),
                    ("t.custbody_dbti_purchase_subcategory", nameof(SupplierReturnNSDTO.PurchaseSubCategoryId)),
                    ("BUILTIN.DF(t.custbody_dbti_purchase_subcategory)", nameof(SupplierReturnNSDTO.PurchaseSubCategoryName)),
                    ("tf.tranid", nameof(SupplierReturnNSDTO.CreatedFrom)),
                    ("CONCAT(e.firstname,CONCAT(' ',e.lastname))", nameof(SupplierReturnNSDTO.PreparedBy))
                )
                .From("transaction t")
                .LeftJoin("CUSTOMLIST_DBTI_CR_APPROVAL_STATUSES s", on: "s.id = t.custbody_dbti_custom_approval_status")
                .LeftJoin("transactionline ml", "ml.mainline = 'T' and ml.transaction = t.id")
                .LeftJoin("employee e", on: "e.id = t.custbody_dbti_prepared_by")
                .LeftJoin("transaction tf", on: "tf.id = ml.createdfrom")
                .WithSubsidiaries(httpContextAccessor, "t")
                .WithFilters(
                    DataGridFilterUtilities.Equal("t.recordtype", "vendorreturnauthorization"),
                    DataGridFilterUtilities.Equal("t.tranid", referenceNumber)
                )
                .Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<SupplierReturnNSDTO>(query.Query);
        var nsdto = response.items.FirstOrDefault();
        if (nsdto is null) return null;

        return nsdto.Adapt(new SupplierReturnDTO
        {
            Location = new() { Id = nsdto.LocationId, Name = nsdto.LocationName },
            ReturnCategory = new() { Id = nsdto.CategoryId, Name = nsdto.CategoryName },
            Status = new() { Id = nsdto.StatusId, Name = nsdto.StatusName },
            Vendor = new() { Id = nsdto.VendorId, Name = nsdto.VendorName },
            Subsidiary = new() { Id= nsdto.SubsidiaryId, Name = nsdto.SubsidiaryName },
            PurchaseCategory = new() { Id = nsdto.PurchaseCategoryId, Name = nsdto.PurchaseCategoryName},
            PurchaseSubcategory = new() { Id = nsdto.PurchaseSubCategoryId, PurchaseCategoryId = nsdto.PurchaseCategoryId, Name = nsdto.PurchaseSubCategoryName},
        });
    }

    public async Task<(IEnumerable<ReturnCategoryDTO> Data, int Count)> GetReturnCategories(DataGridIntent intent)
    {
        var query = builderFactory.Create()
            .Select(
                ("id", nameof(ReturnCategoryDTO.Id)),
                ("name", nameof(ReturnCategoryDTO.Name))
            )
            .From("CUSTOMLIST_DBTI_RETURN_CATEGORY_LIST")
            .WithDatagridIntent(intent)
            .Build();

        var response = await query.ExecuteWithPaging<ReturnCategoryDTO>(netsuiteService);
        return (response.items, response.totalResults);
    }

    public async Task<IEnumerable<SupplierReturnLineDTO>> GetReturnLinesAsync(string referenceNumber)
    {
        var query = builderFactory.Create()
            .Select(
                ("item.id", nameof(SupplierReturnLineNSDTO.ItemId)),
                ("item.itemid", nameof(SupplierReturnLineNSDTO.ItemCode)),
                ("uom.unitName", nameof(SupplierReturnLineNSDTO.UoMName)),
                ("uom.internalid", nameof(SupplierReturnLineNSDTO.UoMId)),
                ("uom.conversionrate", nameof(SupplierReturnLineNSDTO.UoMRate)),
                ("BUILTIN.DF(tl.location)", nameof(SupplierReturnLineNSDTO.LocationName)),
                ("tl.location", nameof(SupplierReturnLineNSDTO.LocationId)),
                ("item.displayname", nameof(SupplierReturnLineNSDTO.ItemDescription)),
                ("-(tl.quantity / uom.conversionrate)", nameof(SupplierReturnLineNSDTO.QuantityAlloted)),
                ("(iil.quantityavailable / uom.conversionrate)", nameof(SupplierReturnLineNSDTO.QuantityAvailable)),
                ("iil.quantityonhand", nameof(SupplierReturnLineNSDTO.QuantityOnHand)),
                ("BUILTIN.DF(tl.custcol_dbti_vendor)", nameof(SupplierReturnLineNSDTO.VendorName)),
                ("tl.custcol_dbti_vendor", nameof(SupplierReturnLineNSDTO.VendorId)),
                ("ml.location", nameof(SupplierReturnLineNSDTO.HeaderLocationId))
            )
            .From("transactionline tl")
            .Join("transaction t", on: "tl.transaction = t.id")
            .Join("item", on: "tl.item = item.id")
            .LeftJoin("unitsTypeUom uom", on: "tl.units = uom.internalid")
            .LeftJoin("transactionline ml", on: "ml.mainline = 'T' AND ml.transaction = tl.transaction")
            .LeftJoin("inventoryitemlocations iil", on: "tl.item = iil.item AND ml.location = iil.location")
            .WithFilters(
                DataGridFilterUtilities.Equal("t.recordtype", "vendorreturnauthorization"),
                DataGridFilterUtilities.Equal("t.tranid", referenceNumber)
            )
            .Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<SupplierReturnLineNSDTO>(query.Query);
        foreach (var locationGroup in response.items.GroupBy(line => line.LocationId > 0 ? line.LocationId : line.HeaderLocationId))
        {
            if (locationGroup.Key is not int locationId || locationId <= 0) continue;

            var itemIds = locationGroup.Select(line => line.ItemId).Distinct().ToArray();
            var preferredVendorQuery = builderFactory.Create()
                .Select(
                    ("item.id", nameof(ItemsNSDTO.Id)),
                    ("pv.vendor", nameof(ItemsNSDTO.PreferredVendorId)),
                    ("BUILTIN.DF(pv.vendor)", nameof(ItemsNSDTO.PreferredVendorName)),
                    ("loc.subsidiary", nameof(ItemsNSDTO.SubsidiaryId))
                )
                .From("item")
                .Join("location loc", on: $"loc.id = {locationId}")
                .LeftJoin(SuiteQLFragments.PreferredVendorForLocation(locationId) + " pv", on: "pv.item = item.id")
                .WithFilters(DataGridFilterUtilities.In("item.id", itemIds.Select(id => id.ToString()).ToArray()))
                .Build();
            var preferredVendors = await netsuiteService.ExecuteSuiteQLQuery<ItemsNSDTO>(preferredVendorQuery.Query);
            var preferredVendorsByItem = preferredVendors.items
                .GroupBy(item => item.Id)
                .ToDictionary(group => group.Key, group => group.ToList());

            foreach (var line in locationGroup)
            {
                if (!preferredVendorsByItem.TryGetValue(line.ItemId, out var matches)) continue;
                var vendorIds = matches.Select(match => match.PreferredVendorId).Distinct().ToArray();
                if (vendorIds.Length != 1 || vendorIds[0] is not int vendorId) continue;

                line.PreferredVendorId = vendorId;
                line.PreferredVendorName = matches.First().PreferredVendorName;
            }
        }
        return response.items.Select(ConvertLineDTO);
    }

    public async Task<(IEnumerable<SupplierReturnDataGridDTO> Data, int Count)> GetReturnsDataGridAsync(DataGridIntent intent)
    {
        if (intent.Sorts.Count == 0)
            intent.Sorts.Add(DataGridSortUtilities.Descending(nameof(SupplierReturnDataGridDTO.DateLastModified)));
        var query = builderFactory.Create()
                .Select(
                    ("t.id", nameof(SupplierReturnDataGridDTO.Id)),
                    ("BUILTIN.DF(t.entity)", nameof(SupplierReturnDataGridDTO.VendorName)),
                    ("BUILTIN.DF(t.custbody_dbti_return_category)", nameof(SupplierReturnDataGridDTO.CategoryName)),
                    ("CONCAT(e.firstname,CONCAT(' ',e.lastname))", nameof(SupplierReturnDataGridDTO.PreparedBy)),
                    ("t.tranid", nameof(SupplierReturnDataGridDTO.ReferenceNumber)),
                    ("tfrom.tranid", nameof(SupplierReturnDataGridDTO.CreatedFrom)),
                    ("t.memo", nameof(SupplierReturnDataGridDTO.Memo)),
                    ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(SupplierReturnDataGridDTO.Date)),
                    ("TO_CHAR(t.lastmodifieddate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(SupplierReturnDataGridDTO.DateLastModified)),
                    ("s.name", nameof(SupplierReturnDataGridDTO.StatusName))
                )
                .From("transaction t")
                .LeftJoin("CUSTOMLIST_DBTI_CR_APPROVAL_STATUSES s", on: "s.id = t.custbody_dbti_custom_approval_status")
                .LeftJoin("transactionline ml", on: "ml.mainline = 'T' and t.id = ml.transaction")
                .LeftJoin("employee e", on: "e.id = t.custbody_dbti_prepared_by")
                .LeftJoin("transaction tfrom", on: "tfrom.id = ml.createdfrom")
                .WithSubsidiaries(httpContextAccessor, "t")
                .WithFilters(
                    DataGridFilterUtilities.Equal("t.recordtype", "vendorreturnauthorization"),
                    DataGridFilterUtilities.Any(
                        DataGridFilterUtilities.Equal("t.custbody_dbti_purchase_category", PurchaseCategoryRules.NonTradeCategoryId),
                        DataGridFilterUtilities.In("t.custbody_dbti_purchase_subcategory", new string[] { "1", "2", "5" }))
                )
                .WithPropertyMap(nameof(SupplierReturnDataGridDTO.Date), "t.trandate")
                .WithPropertyMap(nameof(SupplierReturnDataGridDTO.DateLastModified), "t.lastmodifieddate")
                .WithDatagridIntent(intent)
                .Build();

        var response = await query.ExecuteWithPaging<SupplierReturnDataGridDTO>(netsuiteService);
        return (response.items, response.totalResults);
    }

    public async Task<(IEnumerable<ReturnStatusDTO> Data, int Count)> GetReturnStatuses(DataGridIntent intent)
    {
        var query = builderFactory.Create() 
            .Select(
                ("id", nameof(ReturnStatusDTO.Id)),
                ("name", nameof(ReturnStatusDTO.Name))
            )
            .From("VendorReturnAuthorizationStatus")
            .WithDatagridIntent(intent)
            .Build();

        var response = await query.ExecuteWithPaging<ReturnStatusDTO>(netsuiteService);

        return (response.items, response.totalResults);
    }

    public async Task<bool> CreateSupplierReturn(SupplierReturnDTO data)
    {
        if (data.SourcePO is null) return await CreateNewSupplierReturn(data);
        return await CreateSupplierReturnFromPurchaseOrder(data);
    }

    public async Task<bool> SubmitSupplierReturnForApproval(SupplierReturnDTO dto)
    {
        await ValidatePreferredVendorAsync(dto, validateTransactionLineVendor: false);
        await ValidateOnHandQuantitiesAsync(dto);
        var state = await ReadApprovalEligibilityAsync(dto.Id);
        if (IsAutoApprovalEligible(state))
        {
            await SetNativeAndCustomApprovalAsync(dto.Id);
            return true;
        }
        if (state.NativeStatus != "A")
            throw new InvalidOperationException("Only an RTS pending native approval can be submitted as Pending Approval. Refresh the record.");
        var pendingStatusId = ResolvePendingApprovalStatus(state.NextApproverRole);
        var payloadString = JsonSerializer.Serialize(new
        {
            custbody_dbti_submitted_for_approval = true,
            custbody_dbti_custom_approval_status = pendingStatusId
        });
        var url = $"{netsuiteService.GetRestAPIURI}/record/v1/vendorReturnAuthorization/{dto.Id}";
        try
        {
            _ = await netsuiteService.MakeRequest<object>(url, payloadString, HttpMethod.Patch,
                kind: NetSuiteRequestKind.Write);
        }
        catch (Exception ex) when (ex.Message.Equals("Empty response from NetSuite API", StringComparison.OrdinalIgnoreCase))
        {
            // A 204 PATCH is successful even when NetSuite returns no body.
        }
        var submitted = await ReadApprovalEligibilityAsync(dto.Id);
        for (var attempt = 0; (submitted.NativeStatus != "A" || submitted.CustomApprovalStatusId != pendingStatusId) && attempt < 3; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            submitted = await ReadApprovalEligibilityAsync(dto.Id);
        }
        if (submitted.NativeStatus == "A"
            && submitted.CustomApprovalStatusId == NetSuiteApprovalStatus.Approved)
        {
            var correctionPayload = JsonSerializer.Serialize(new
            {
                custbody_dbti_submitted_for_approval = true,
                custbody_dbti_custom_approval_status = pendingStatusId
            });
            try
            {
                _ = await netsuiteService.MakeRequest<object>(url, correctionPayload, HttpMethod.Patch,
                    kind: NetSuiteRequestKind.Write);
            }
            catch (Exception ex) when (ex.Message.Equals("Empty response from NetSuite API", StringComparison.OrdinalIgnoreCase))
            {
                // A 204 PATCH is successful even when NetSuite returns no body.
            }
            await Task.Delay(TimeSpan.FromSeconds(1));
            submitted = await ReadApprovalEligibilityAsync(dto.Id);
            for (var attempt = 0; submitted.NativeStatus == "A" && submitted.CustomApprovalStatusId != pendingStatusId && attempt < 3; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
                submitted = await ReadApprovalEligibilityAsync(dto.Id);
            }
        }
        if (submitted.NativeStatus != "A" || submitted.CustomApprovalStatusId != pendingStatusId)
            throw new InvalidOperationException($"RTS {dto.Id} submission was accepted, but Pending Approval was not preserved: expected native A/custom {pendingStatusId}; actual native {submitted.NativeStatus ?? "missing"}/custom {submitted.CustomApprovalStatusId?.ToString() ?? "missing"}. Next approver: {state.NextApproverRole ?? "missing"}. Check the NetSuite workflow and refresh the record before retrying.");
        return true;
    }

    // IDs are from the NetSuite custom approval list, not the local status enum.
    private static int ResolvePendingApprovalStatus(string? role) => role?.Trim().ToUpperInvariant() switch
    {
        "WAREHOUSE MANAGER" => 19,
        "AREA MANAGER" => 25,
        _ => throw new InvalidOperationException("The RTS Next Approver Role must be Warehouse Manager or Area Manager before submission. Ask the NetSuite administrator to verify the location routing. No submission was sent.")
    };

    public sealed class ApprovalEligibility
    {
        public int Id { get; set; }
        public string? PurchaseCategory { get; set; }
        public string? ReturnCategory { get; set; }
        public string? NativeStatus { get; set; }
        public int? CustomApprovalStatusId { get; set; }
        public string? SubmittedForApproval { get; set; }
        public string? NextApproverRole { get; set; }
    }

    private async Task<ApprovalEligibility> ReadApprovalEligibilityAsync(int recordId, CancellationToken ct = default)
    {
        if (recordId <= 0) throw new ArgumentOutOfRangeException(nameof(recordId));
        var query = builderFactory.Create()
            .Select(("t.id", nameof(ApprovalEligibility.Id)),
                ("BUILTIN.DF(t.custbody_dbti_purchase_category)", nameof(ApprovalEligibility.PurchaseCategory)),
                ("BUILTIN.DF(t.custbody_dbti_return_category)", nameof(ApprovalEligibility.ReturnCategory)),
                ("t.status", nameof(ApprovalEligibility.NativeStatus)),
                ("t.custbody_dbti_custom_approval_status", nameof(ApprovalEligibility.CustomApprovalStatusId)),
                ("t.custbody_dbti_submitted_for_approval", nameof(ApprovalEligibility.SubmittedForApproval)),
                ("t.custbody_dbti_next_approver_role", nameof(ApprovalEligibility.NextApproverRole)))
            .From("transaction t")
            .WithSubsidiaries(httpContextAccessor, "t")
            .WithFilters(DataGridFilterUtilities.Equal("t.id", recordId),
                DataGridFilterUtilities.Equal("t.recordtype", "vendorreturnauthorization"))
            .Build();
        var response = await netsuiteService.ExecuteSuiteQLQuery<ApprovalEligibility>(query.Query, ct: ct);
        return response.items.SingleOrDefault()
            ?? throw new InvalidOperationException("The RTS could not be accessed to verify its current approval eligibility. Refresh the record before retrying.");
    }

    private static bool IsAutoApprovalEligible(ApprovalEligibility state) =>
        string.Equals(state.PurchaseCategory?.Trim(), "Non-trade", StringComparison.OrdinalIgnoreCase)
        || (string.Equals(state.PurchaseCategory?.Trim(), "Trade", StringComparison.OrdinalIgnoreCase)
            && string.Equals(state.ReturnCategory?.Trim(), "Bad Order", StringComparison.OrdinalIgnoreCase));

    private async Task SetNativeAndCustomApprovalAsync(int recordId, CancellationToken ct = default)
    {
        var uri = $"{netsuiteService.GetRestletURI}?script=1848&deploy=1";
        var payload = JsonSerializer.Serialize(new
        {
            type = "vendorreturnauthorization",
            id = recordId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            values = new
            {
                orderstatus = "B",
                custbody_dbti_custom_approval_status = NetSuiteApprovalStatus.Approved.ToString(System.Globalization.CultureInfo.InvariantCulture),
                custbody_dbti_submitted_for_approval = true
            },
            options = new { enableSourcing = false, ignoreMandatoryFields = true }
        });
        var result = await netsuiteService.MakeRequest<JsonElement>(uri, payload, HttpMethod.Put,
            kind: NetSuiteRequestKind.Write, ct: ct);
        if (result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True
            || !result.TryGetProperty("id", out var returnedId)
            || !int.TryParse(returnedId.ToString(), out var confirmedId) || confirmedId != recordId)
            throw new InvalidOperationException($"NetSuite did not confirm the approval RESTlet result for RTS {recordId}. The request may have changed the record; refresh and check NetSuite before retrying.");
        var confirmed = await ReadApprovalEligibilityAsync(recordId, ct);
        // SuiteQL may lag a successful record write. Retry reads only, never the
        // approval write, so workflow actions are not executed repeatedly.
        for (var attempt = 0; confirmed.NativeStatus == "A" && attempt < 3; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            confirmed = await ReadApprovalEligibilityAsync(recordId, ct);
        }
        if (confirmed.NativeStatus != "B")
            throw new InvalidOperationException($"The approval RESTlet reported success for RTS {recordId}, but native status is {confirmed.NativeStatus ?? "missing"} (expected Pending Return/B). Custom fields may already have changed. Ask the NetSuite administrator to check whether the RESTlet needs to load and save the record instead of submitFields. Refresh and check NetSuite before retrying.");
    }

    public async Task<bool> ApproveSupplierReturnAsync(
        int recordId, IReadOnlyList<int> allowedSubsidiaries, CancellationToken ct = default)
    {
        if (recordId <= 0) throw new ArgumentOutOfRangeException(nameof(recordId));
        if (allowedSubsidiaries.Count == 0 || allowedSubsidiaries.Any(id => id <= 0))
            throw new InvalidOperationException("Your subsidiary access could not be established. Sign in again or contact an administrator.");

        // Re-read the current NetSuite state and scope before writing; never trust a
        // status or subsidiary supplied by the browser.
        var query = builderFactory.Create()
            .Select(
                ("t.id", nameof(SupplierReturnApprovalStateNSDTO.Id)),
                ("t.subsidiary", nameof(SupplierReturnApprovalStateNSDTO.SubsidiaryId)),
                ("t.custbody_dbti_submitted_for_approval", nameof(SupplierReturnApprovalStateNSDTO.SubmittedForApprovals)),
                ("t.custbody_dbti_custom_approval_status", nameof(SupplierReturnApprovalStateNSDTO.ApprovalStatusId)))
            .From("transaction t")
            .WithFilters(
                DataGridFilterUtilities.Equal("t.id", recordId),
                DataGridFilterUtilities.Equal("t.recordtype", "vendorreturnauthorization"),
                DataGridFilterUtilities.In("t.subsidiary", allowedSubsidiaries.ToArray()))
            .Build();
        var response = await netsuiteService.ExecuteSuiteQLQuery<SupplierReturnApprovalStateNSDTO>(query.Query, ct: ct);
        var current = response.items.SingleOrDefault()
            ?? throw new InvalidOperationException("The selected RTS is not accessible or no longer exists.");

        if (!current.SubmittedForApprovals.Equals("T", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Submit this RTS for approval before approving it.");
        var eligibility = await ReadApprovalEligibilityAsync(recordId, ct);
        if (!IsAutoApprovalEligible(eligibility))
            throw new InvalidOperationException("WMS can approve only Trade / Bad Order RTS records or Non-trade RTS records.");
        await SetNativeAndCustomApprovalAsync(recordId, ct);
        return true;
    }

    public async Task<bool> CreateNewSupplierReturn(SupplierReturnDTO data)
    {
        ValidateCreationQuantities(data);
        await ValidatePreferredVendorAsync(data);
        await ValidateOnHandQuantitiesAsync(data);
        var departmentId = await CreatorDepartmentResolver.ResolveAsync(data.PreparedById, netsuiteService, builderFactory);
        string payload = CreatePayload(data, departmentId, isCreation: true);
        var uri = netsuiteService.GetRestAPIURI + "/record/v1/vendorReturnAuthorization";

        var receipt = await netsuiteService.CreateRecordAsync(uri, payload);
        await EnsureCreatedSupplierReturnIsDraftAsync(receipt);

        return true;
    }

    public async Task<bool> UpdateSupplierReturn(SupplierReturnDTO data)
    {
        // Legacy RTS lines may not have custcol_dbti_vendor populated. This field
        // is not editable in the WMS; when saving an update, backfill it from the
        // selected header vendor after item-master validation confirms eligibility.
        foreach (var line in data.Lines.Where(line => line.Vendor is null))
            line.Vendor = data.Vendor;

        await ValidatePreferredVendorAsync(data);
        await ValidateOnHandQuantitiesAsync(data);
        var departmentId = await CreatorDepartmentResolver.ResolveExistingAsync(data.Id, netsuiteService, builderFactory);
        string payload = CreatePayload(data, departmentId);
        var uri = netsuiteService.GetRestAPIURI + $"/record/v1/vendorReturnAuthorization/{data.Id}?replace=item";

        try
        {
            _ = await netsuiteService.MakeRequest<object>(uri, payload, HttpMethod.Patch);
        }
        catch (Exception ex) when (ex.Message.Equals("Empty response from NetSuite API", StringComparison.OrdinalIgnoreCase))
        {
            // Empty response is but http response is a success status code
        }

        return true;
    }

    public async Task<bool> CreateSupplierReturnFromPurchaseOrder(SupplierReturnDTO data)
    {
        if (data.SourcePO is null) throw new InvalidOperationException("INTERNAL ERROR: No purchase order reference given");
        ValidateCreationQuantities(data);
        await ValidatePreferredVendorAsync(data);
        await ValidateOnHandQuantitiesAsync(data);
        var departmentId = await CreatorDepartmentResolver.ResolveAsync(data.PreparedById, netsuiteService, builderFactory);
        var payload = new
        {
            department = departmentId,
            custbody_dbti_return_category = data.ReturnCategory?.Id ?? null,
            custbody_dbti_created_in_wms = true,
            custbody_dbti_custom_approval_status = NetSuiteApprovalStatus.Draft,
            custbody_dbti_submitted_for_approval = false,
            orderStatus = "A",
            memo = data.Memo,
        };
        var payloadString = JsonSerializer.Serialize(payload, jsonOpts);
        var uri = netsuiteService.GetRestAPIURI + $"/record/v1/purchaseOrder/{data.SourcePO}/!transform/vendorReturnAuthorization";

        var receipt = await netsuiteService.CreateRecordAsync(uri, payloadString);
        await EnsureCreatedSupplierReturnIsDraftAsync(receipt);

        return true;
    }


    public async Task<SupplierReturnDTO?> GetReturnFromPurchaseOrderAsync(string purchaseOrderId)
    {
        var query = builderFactory.Create()
                .Select(
                    ("t.id", nameof(SupplierReturnNSDTO.SourcePO)),
                    ("BUILTIN.DF(t.entity)", nameof(SupplierReturnNSDTO.VendorName)),
                    ("t.entity", nameof(SupplierReturnNSDTO.VendorId)),
                    ("t.tranid", nameof(SupplierReturnNSDTO.ReferenceNumber)),
                    ("ml.location", nameof(SupplierReturnNSDTO.LocationId)),
                    ("t.subsidiary", nameof(SupplierReturnNSDTO.SubsidiaryId)),
                    ("BUILTIN.DF(t.subsidiary)", nameof(SupplierReturnNSDTO.SubsidiaryName)),
                    ("BUILTIN.DF(ml.location)", nameof(SupplierReturnNSDTO.LocationName)),
                    ("categ.id", nameof(SupplierReturnNSDTO.PurchaseCategoryId)),
                    ("categ.name", nameof(SupplierReturnNSDTO.PurchaseCategoryName)),
                    ("subcat.id", nameof(SupplierReturnNSDTO.PurchaseSubCategoryId)),
                    ("subcat.name", nameof(SupplierReturnNSDTO.PurchaseSubCategoryName)),
                    ("t.memo", nameof(SupplierReturnNSDTO.Memo)),
                    ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(SupplierReturnNSDTO.Date))
                )
                .From("transaction t")
                .Join("VendorReturnAuthorizationStatus s", "t.status = s.id")
                .LeftJoin("transactionline ml", "ml.mainline = 'T' and ml.transaction = t.id")
                .LeftJoin("CUSTOMLIST_DBTI_PURCHASE_CATEGORY_LIST categ", "t.custbody_dbti_purchase_category = categ.id")
                .LeftJoin("CUSTOMRECORD_DBTI_PURCHASE_CATEGORIES subcat", "t.custbody_dbti_purchase_subcategory = subcat.id")
                .WithSubsidiaries(httpContextAccessor, "t")
                .WithFilters(
                    DataGridFilterUtilities.Equal("t.recordtype", "purchaseorder"),
                    DataGridFilterUtilities.Equal("t.status", "F"),
                    DataGridFilterUtilities.Equal("t.tranid", purchaseOrderId)
                )
                .Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<SupplierReturnNSDTO>(query.Query);
        var nsdto = response.items.FirstOrDefault();
        if (nsdto is null) return null;

        return nsdto.Adapt(new SupplierReturnDTO
        {
            Location = new() { Id = nsdto.LocationId, Name = nsdto.LocationName },
            Vendor = new() { Id = nsdto.VendorId, Name = nsdto.VendorName },
            Subsidiary = new() { Id = nsdto.SubsidiaryId, Name = nsdto.SubsidiaryName },
            PurchaseCategory = new() { Id = nsdto.PurchaseCategoryId, Name = nsdto.PurchaseCategoryName },
            PurchaseSubcategory = new() { Id = nsdto.PurchaseSubCategoryId, Name = nsdto.PurchaseSubCategoryName, PurchaseCategoryId = nsdto.PurchaseCategoryId },
        });
    }

    public async Task<IEnumerable<SupplierReturnLineDTO>> GetReturnFromPurchaseOrderLinesAsync(string purchaseOrderId)
    {
        var query = builderFactory.Create()
            .Select(
                ("item.itemid", nameof(SupplierReturnLineNSDTO.ItemCode)),
                ("item.id", nameof(SupplierReturnLineNSDTO.ItemId)),
                ("tl.id", nameof(SupplierReturnLineNSDTO.LineNumber)),
                ("uom.unitName", nameof(SupplierReturnLineNSDTO.UoMName)),
                ("uom.internalid", nameof(SupplierReturnLineNSDTO.UoMId)),
                ("uom.conversionrate", nameof(SupplierReturnLineNSDTO.UoMRate)),
                ("BUILTIN.DF(tl.location)", nameof(SupplierReturnLineNSDTO.LocationName)),
                ("tl.location", nameof(SupplierReturnLineNSDTO.LocationId)),
                ("item.displayname", nameof(SupplierReturnLineNSDTO.ItemDescription)),
                ("(iil.quantityavailable / uom.conversionrate)", nameof(SupplierReturnLineNSDTO.QuantityAvailable)),
                ("iil.quantityonhand", nameof(SupplierReturnLineNSDTO.QuantityOnHand)),
                ("(tl.quantity / uom.conversionrate)", nameof(SupplierReturnLineNSDTO.QuantityAlloted)),
                ("BUILTIN.DF(tl.custcol_dbti_vendor)", nameof(SupplierReturnLineNSDTO.VendorName)),
                ("tl.custcol_dbti_vendor", nameof(SupplierReturnLineNSDTO.VendorId))
            )
            .From("transactionline tl")
            .Join("transaction t", on: "tl.transaction = t.id")
            .Join("item", on: "tl.item = item.id")
            .LeftJoin("inventoryitemlocations iil", on: "tl.item = iil.item AND tl.location = iil.location")
            .LeftJoin("unitsTypeUom uom", on: "tl.units = uom.internalid")
            .WithFilters(
                DataGridFilterUtilities.Equal("t.recordtype", "purchaseorder"),
                DataGridFilterUtilities.Equal("t.tranid", purchaseOrderId)
            )
            .Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<SupplierReturnLineNSDTO>(query.Query);
        return response.items.Select(ConvertLineDTO);
    }

    public async Task<(IEnumerable<PurchaseOrderDataGridDTO>, int)> GetPurchaseOrdersListAsync(DataGridIntent intent)
    {
        var builder = builderFactory.Create()
            .Select(
                ("t.id", nameof(PurchaseOrderDataGridDTO.Id)),
                ("t.tranid", nameof(PurchaseOrderDataGridDTO.ReferenceNumber)),
                ("TO_CHAR(t.trandate, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(PurchaseOrderDataGridDTO.Date)),
                ("TO_CHAR(t.custbody_dbti_order_date, 'YYYY-MM-DD\"T\"HH24:MI:SS')", nameof(PurchaseOrderDataGridDTO.DeliveryDate)),
                ("BUILTIN.DF(tl.entity)", nameof(PurchaseOrderDataGridDTO.VendorName)),
                ("t.memo", nameof(PurchaseOrderDataGridDTO.Memo)),
                ("s.name", nameof(PurchaseOrderDataGridDTO.Status)),
                ("s.id", nameof(PurchaseOrderDataGridDTO.StatusId))
            )
            .From("transaction t")
            .WithSubsidiaries(httpContextAccessor, "t")
            .LeftJoin("transactionline tl", on: "t.id = tl.transaction AND tl.mainline = 'T'")
            .LeftJoin("purchaseorderstatus s", on: "t.status = s.id")
            .WithDatagridIntent(intent)
            .WithFilters(
                DataGridFilterUtilities.Equal("t.recordtype", "purchaseorder"),
                DataGridFilterUtilities.In("t.status", new string[] {"F", "G"})
            );

        SuiteQLQuery query = builder.Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<PurchaseOrderDataGridDTO>(query.Query, limit: query.Limit, offset: query.Offset);
        return (response.items, response.totalResults);
    }

    public async Task<(IEnumerable<PurchaseCategoryDTO>, int count)> GetPurchaseCategoriesAsync(DataGridIntent intent)
    {
        var builder = builderFactory.Create()
            .Select(
                ("id", nameof(PurchaseCategoryDTO.Id)),
                ("name", nameof(PurchaseCategoryDTO.Name))
            )
            .From("CUSTOMLIST_DBTI_PURCHASE_CATEGORY_LIST")
            .WithDatagridIntent(intent);

        var response = await builder.Build().ExecuteWithPaging<PurchaseCategoryDTO>(netsuiteService);
        return (response.items, response.totalResults);
    }

    public async Task<(IEnumerable<PurchaseSubCategoryDTO>, int count)> GetPurchaseSubcategoriesAsync(DataGridIntent intent)
    {
        var builder = builderFactory.Create()   
            .Select(
                ("id", nameof(PurchaseSubCategoryDTO.Id)),
                ("name", nameof(PurchaseSubCategoryDTO.Name)),
                ("custrecord_dbti_psc_purchase_category", nameof(PurchaseSubCategoryDTO.PurchaseCategoryId))
            )
            .From("CUSTOMRECORD_DBTI_PURCHASE_CATEGORIES")
            .WithDatagridIntent(intent);

        var response = await builder.Build().ExecuteWithPaging<PurchaseSubCategoryDTO>(netsuiteService);
        return (response.items, response.totalResults);
    }

    private async Task EnsureCreatedSupplierReturnIsDraftAsync(NetSuiteCreationReceiptDTO receipt)
    {
        var location = receipt.Location;
        var path = Uri.TryCreate(location, UriKind.Absolute, out var absoluteLocation)
            ? absoluteLocation.AbsolutePath
            : location?.Split('?', '#')[0];
        var segments = path?.TrimEnd('/').Split('/');
        if (segments is null
            || segments.Length < 2
            || !segments[^2].Equals("vendorReturnAuthorization", StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(segments[^1], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var recordId)
            || recordId <= 0)
            throw new InvalidOperationException("NetSuite created the RTS but did not return a valid record location, so its Draft status could not be confirmed.");

        await PatchDraftAsync();
        var created = await ReadUntilDraftAsync();
        if (!IsDraft(created))
        {
            await PatchDraftAsync();
            created = await ReadUntilDraftAsync();
        }

        if (!IsDraft(created))
            throw new InvalidOperationException($"RTS {recordId} was created, but NetSuite did not preserve Draft status and an unsubmitted state: native {created.NativeStatus ?? "missing"}/custom {created.CustomApprovalStatusId?.ToString() ?? "missing"}/submitted {created.SubmittedForApproval ?? "missing"}. Refresh the record and check its approval workflow before retrying.");

        async Task PatchDraftAsync()
        {
            var uri = $"{netsuiteService.GetRestAPIURI}/record/v1/vendorReturnAuthorization/{recordId}";
            var payload = JsonSerializer.Serialize(new
            {
                custbody_dbti_custom_approval_status = NetSuiteApprovalStatus.Draft,
                custbody_dbti_submitted_for_approval = false
            });
            try
            {
                _ = await netsuiteService.MakeRequest<object>(uri, payload, HttpMethod.Patch,
                    kind: NetSuiteRequestKind.Write);
            }
            catch (Exception ex) when (ex.Message.Equals("Empty response from NetSuite API", StringComparison.OrdinalIgnoreCase))
            {
                // Empty response is but http response is a success status code
            }
        }

        async Task<ApprovalEligibility> ReadUntilDraftAsync()
        {
            var current = await ReadApprovalEligibilityAsync(recordId);
            for (var attempt = 0; !IsDraft(current) && attempt < 3; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
                current = await ReadApprovalEligibilityAsync(recordId);
            }
            return current;
        }

        static bool IsDraft(ApprovalEligibility state) =>
            state.CustomApprovalStatusId == NetSuiteApprovalStatus.Draft
            && string.Equals(state.SubmittedForApproval, "F", StringComparison.OrdinalIgnoreCase);
    }

    private string CreatePayload(SupplierReturnDTO data, int departmentId, bool isCreation = false)
    {
        var anon = new
        {
            entity = data.Vendor?.Id ?? null,
            location = data.Location?.Id ?? null,
            department = departmentId,
            Class = 1, //external
            subsidiary = data.Subsidiary?.Id ?? null,
            custbody_dbti_prepared_by = data.PreparedById,
            custbody_dbti_return_category = data.ReturnCategory?.Id ?? null,
            custbody_dbti_purchase_category = data.PurchaseSubcategory != null ? data.PurchaseSubcategory.PurchaseCategoryId : data.PurchaseCategory?.Id ?? null,
            custbody_dbti_purchase_subcategory = data.PurchaseSubcategory?.Id ?? null,
            memo = data.Memo,       
            orderStatus = "A",
            custbody_dbti_created_in_wms = true,
            custbody_dbti_custom_approval_status = isCreation ? (int?)NetSuiteApprovalStatus.Draft : null,
            custbody_dbti_submitted_for_approval = isCreation ? (bool?)false : null,
            item = new
            {
                items = data.Lines.Select(x => new
                {
                    item = x.ItemId,
                    quantity = x.QuantityAlloted,
                    department = departmentId,
                     units = x.UoM?.Id.ToString() ?? null,
                     custcol_dbti_vendor = x.Vendor is not null ? new { id = x.Vendor.Id.ToString() } : null
                 })
             }
         };

         return JsonSerializer.Serialize(anon, jsonOpts);
     }

    private readonly JsonSerializerOptions jsonOpts = new JsonSerializerOptions
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    private SupplierReturnLineDTO ConvertLineDTO (SupplierReturnLineNSDTO nsdto)
    {
        return nsdto.Adapt(new SupplierReturnLineDTO() 
        { 
            UoM = new() { Id = nsdto.UoMId, Name = nsdto.UoMName, ConversionRate = nsdto.UoMRate },
            Location = new () { Id = nsdto.LocationId, Name = nsdto.LocationName },
            Vendor = nsdto.VendorId.HasValue ? new Application.DataTransferObjects.Others.VendorDTO { Id = nsdto.VendorId.Value, Name = nsdto.VendorName ?? string.Empty } : null,
            PreferredVendor = nsdto.PreferredVendorId.HasValue ? new Application.DataTransferObjects.Others.VendorDTO { Id = nsdto.PreferredVendorId.Value, Name = nsdto.PreferredVendorName ?? string.Empty } : null
        });
    }

    private static void ValidateCreationQuantities(SupplierReturnDTO data)
    {
        if (data.Lines is null || !data.Lines.Any())
            throw new InvalidOperationException("Add at least one RTS line before creating the return.");

        var invalidLines = data.Lines.Select((line, index) => (line, index))
            .Where(entry => entry.line.QuantityAlloted <= 0)
            .Select(entry => entry.line.LineNumber?.ToString() ?? (entry.index + 1).ToString());
        var numbers = string.Join(", ", invalidLines);
        if (numbers.Length > 0)
            throw new InvalidOperationException($"Enter a quantity greater than zero on RTS line(s): {numbers}.");
    }

    private async Task ValidateOnHandQuantitiesAsync(SupplierReturnDTO data)
    {
        if (data.Lines is null || !data.Lines.Any()) return;

        var locationId = data.Location?.Id ?? data.Lines.FirstOrDefault()?.Location?.Id;
        if (locationId is null || locationId <= 0)
            throw new InvalidOperationException("A warehouse is required to validate RTS On Hand quantities.");

        var itemIds = data.Lines.Select(line => line.ItemId).Distinct().ToArray();
        var query = builderFactory.Create()
            .Select(
                ("ail.item", nameof(ItemsNSDTO.Id)),
                ("ail.quantityonhand", nameof(ItemsNSDTO.QuantityOnHand))
            )
            .From("aggregateitemlocation ail")
            .WithFilters(
                DataGridFilterUtilities.Equal("ail.location", locationId.Value),
                DataGridFilterUtilities.In("ail.item", itemIds.Select(id => id.ToString()).ToArray())
            )
            .Build();

        var response = await netsuiteService.ExecuteSuiteQLQuery<ItemsNSDTO>(query.Query);
        var onHandByItem = response.items.ToDictionary(item => item.Id, item => item.QuantityOnHand);
        var invalidLines = data.Lines
            .Where(line =>
            {
                var rate = line.UoM?.ConversionRate ?? 1m;
                return line.QuantityAlloted < 0 || rate <= 0;
            })
            .Select(line => line.LineNumber?.ToString() ?? line.ItemCode)
            .ToList();

        foreach (var itemLines in data.Lines.GroupBy(line => line.ItemId))
        {
            var totalAllotedInBaseUnits = itemLines.Sum(line => line.QuantityAlloted * (line.UoM?.ConversionRate ?? 1m));
            if (totalAllotedInBaseUnits > onHandByItem.GetValueOrDefault(itemLines.Key))
                invalidLines.AddRange(itemLines.Select(line => line.LineNumber?.ToString() ?? line.ItemCode));
        }

        if (invalidLines.Count > 0)
            throw new InvalidOperationException($"Allotted quantity exceeds current On Hand or is invalid on RTS line(s): {string.Join(", ", invalidLines)}.");
    }

    private async Task ValidatePreferredVendorAsync(SupplierReturnDTO data, bool validateTransactionLineVendor = true)
    {
        var selectedVendorId = data.Vendor?.Id;
        if (data.Subsidiary?.Id is not > 0 || selectedVendorId is null or <= 0)
            throw new InvalidOperationException("A preferred vendor, subsidiary, and warehouse are required to validate RTS items.");

        List<SupplierReturnPreferredVendorLineNSDTO> lines;
        if (data.SourcePO is int sourcePurchaseOrderId)
        {
            // Validate the PO's actual transformed item set, not the line list sent
            // by the browser. REST transform may include PO lines independently of
            // that client-supplied list.
            var poLinesQuery = builderFactory.Create()
                .Select(
                    ("tl.item", nameof(SupplierReturnPreferredVendorLineNSDTO.ItemId)),
                    ("item.itemid", nameof(SupplierReturnPreferredVendorLineNSDTO.ItemCode)),
                    ("tl.id", nameof(SupplierReturnPreferredVendorLineNSDTO.LineNumber)),
                    ("tl.location", nameof(SupplierReturnPreferredVendorLineNSDTO.LocationId)),
                    ("tl.custcol_dbti_vendor", nameof(SupplierReturnPreferredVendorLineNSDTO.VendorId)),
                    ("t.entity", nameof(SupplierReturnPreferredVendorLineNSDTO.PurchaseOrderVendorId)),
                    ("t.subsidiary", nameof(SupplierReturnPreferredVendorLineNSDTO.PurchaseOrderSubsidiaryId))
                )
                .From("transactionline tl")
                .Join("transaction t", on: "tl.transaction = t.id")
                .Join("item", on: "tl.item = item.id")
                .WithSubsidiaries(httpContextAccessor, "t")
                .WithFilters(
                    DataGridFilterUtilities.Equal("t.id", sourcePurchaseOrderId),
                    DataGridFilterUtilities.Equal("t.recordtype", "purchaseorder"),
                    DataGridFilterUtilities.Equal("tl.mainline", "F")
                )
                .Build();

            var poLinesResponse = await netsuiteService.ExecuteSuiteQLQuery<SupplierReturnPreferredVendorLineNSDTO>(poLinesQuery.Query);
            lines = poLinesResponse.items.ToList();
            if (lines.Any(line => line.PurchaseOrderVendorId != selectedVendorId
                || line.PurchaseOrderSubsidiaryId != data.Subsidiary.Id))
            {
                throw new InvalidOperationException("The selected vendor or subsidiary does not match the source purchase order.");
            }
        }
        else
        {
            lines = data.Lines
                .Select(line => new SupplierReturnPreferredVendorLineNSDTO
                {
                    ItemId = line.ItemId,
                    ItemCode = line.ItemCode,
                    LineNumber = line.LineNumber,
                    LocationId = line.Location?.Id,
                    VendorId = line.Vendor?.Id
                })
                .ToList();
        }

        if (lines.Count == 0)
            throw new InvalidOperationException("The Return to Supplier has no item lines to validate.");

        var headerLocationId = data.Location?.Id;
        var lineIssues = new List<string>();
        foreach (var locationGroup in lines.GroupBy(line => line.LocationId ?? headerLocationId))
        {
            if (locationGroup.Key is not int locationId || locationId <= 0)
                throw new InvalidOperationException("A warehouse is required to validate RTS item preferred vendors.");

            var itemIds = locationGroup.Select(line => line.ItemId).Distinct().ToArray();
            var query = builderFactory.Create()
                .Select(
                    ("item.id", nameof(ItemsNSDTO.Id)),
                    ("pv.vendor", nameof(ItemsNSDTO.PreferredVendorId)),
                    ("loc.subsidiary", nameof(ItemsNSDTO.SubsidiaryId))
                )
                .From("item")
                .Join("location loc", on: $"loc.id = {locationId}")
                .LeftJoin(SuiteQLFragments.PreferredVendorForLocation(locationId) + " pv", on: "pv.item = item.id")
                .WithFilters(DataGridFilterUtilities.In("item.id", itemIds.Select(id => id.ToString()).ToArray()))
                .Build();

            var response = await netsuiteService.ExecuteSuiteQLQuery<ItemsNSDTO>(query.Query);
            var itemsById = response.items.GroupBy(item => item.Id).ToDictionary(group => group.Key, group => group.ToList());
            foreach (var line in locationGroup)
            {
                var lineName = line.LineNumber is int number
                    ? $"line {number}"
                    : $"item {line.ItemCode} (ID {line.ItemId})";
                var reasons = new List<string>();
                var diagnosticFacts = new List<string>
                {
                    $"header vendor {selectedVendorId}",
                    $"selected subsidiary {data.Subsidiary.Id}",
                    $"location {locationId}"
                };

                if (validateTransactionLineVendor && data.SourcePO is null && line.VendorId is null)
                {
                    diagnosticFacts.Add("RTS line vendor missing");
                    reasons.Add($"RTS line vendor is missing; selected header vendor is {selectedVendorId}");
                }
                else if (validateTransactionLineVendor && line.VendorId is int lineVendorId && lineVendorId != selectedVendorId)
                {
                    diagnosticFacts.Add($"RTS line vendor {lineVendorId}");
                    reasons.Add($"RTS line vendor {lineVendorId} does not match selected header vendor {selectedVendorId}");
                }
                else if (line.VendorId is int matchingLineVendorId)
                {
                    diagnosticFacts.Add($"RTS line vendor {matchingLineVendorId}");
                }

                if (!itemsById.TryGetValue(line.ItemId, out var itemRows) || itemRows.Count == 0)
                {
                    diagnosticFacts.Add("item-master preferred vendor unavailable");
                    reasons.Add("item was not returned by the subsidiary/location preferred-vendor lookup");
                }
                else
                {
                    var subsidiaries = itemRows.Select(item => item.SubsidiaryId).Distinct().ToArray();
                    var preferredVendors = itemRows.Select(item => item.PreferredVendorId).Distinct().ToArray();
                    var preferredVendorFacts = string.Join(", ", preferredVendors.Select(id => id?.ToString() ?? "none"));
                    diagnosticFacts.Add($"item-master preferred vendor {preferredVendorFacts}");
                    diagnosticFacts.Add($"location subsidiary {string.Join(", ", subsidiaries.Select(id => id?.ToString() ?? "none"))}");

                    if (itemRows.Count > 1)
                    {
                        var vendorList = string.Join(", ", preferredVendors.Select(id => id?.ToString() ?? "none"));
                        reasons.Add($"multiple preferred-vendor rows were found for this item/location (vendor IDs: {vendorList})");
                    }
                    if (subsidiaries.Length != 1 || subsidiaries[0] != data.Subsidiary.Id)
                    {
                        var actualSubsidiaries = string.Join(", ", subsidiaries.Select(id => id?.ToString() ?? "none"));
                        reasons.Add($"line location {locationId} resolves to subsidiary {actualSubsidiaries}, not selected subsidiary {data.Subsidiary.Id}");
                    }
                    if (preferredVendors.Length == 1 && preferredVendors[0] is null)
                        reasons.Add($"item has no preferred vendor for location {locationId}'s subsidiary");
                    else if (preferredVendors.Length != 1)
                    {
                        if (itemRows.Count <= 1)
                            reasons.Add("item has ambiguous preferred-vendor data for this subsidiary");
                    }
                    else if (preferredVendors[0] != selectedVendorId)
                    {
                        reasons.Add($"item preferred vendor {preferredVendors[0]} does not match selected header vendor {selectedVendorId}");
                    }
                }

                if (reasons.Count > 0)
                {
                    var itemLabel = string.IsNullOrWhiteSpace(line.ItemCode) ? $"item ID {line.ItemId}" : $"{line.ItemCode} (ID {line.ItemId})";
                    lineIssues.Add($"{lineName}, {itemLabel} [{string.Join("; ", diagnosticFacts)}]: {string.Join("; ", reasons)}.");
                }
            }
        }

        if (lineIssues.Count > 0)
        {
            throw new InvalidOperationException(
                $"RTS preferred-vendor validation failed (header vendor {selectedVendorId}, subsidiary {data.Subsidiary.Id}): {string.Join(" | ", lineIssues)}");
        }
    }
}
