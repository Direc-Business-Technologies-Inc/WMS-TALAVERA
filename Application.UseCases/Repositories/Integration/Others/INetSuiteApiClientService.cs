using Application.DataTransferObjects.Others.NS;
using Application.DataTransferObjects.Transactions.Commons.NS;
using Application.DataTransferObjects.Transactions.InventoryCounting.NS;
using Application.DataTransferObjects.Transactions.Packing.NS;
using Application.DataTransferObjects.Transactions.Receiving.NS;
using Application.DataTransferObjects.Transactions.TripTicket.NS;
using System.ComponentModel;
namespace Application.UseCases.Repositories.Integration.Others;

public interface INetSuiteApiClientService : INotifyPropertyChanged
{
    Task<NetSuiteCreationReceiptDTO> CreateRecordAsync(string url, string body, CancellationToken ct = default) =>
        MakeRequest<NetSuiteCreationReceiptDTO>(url, body, HttpMethod.Post, ct: ct);
    Task<NetSuiteResponse<T>> ExecuteSuiteQLQuery<T>(string query, int? limit = null, int? offset = null, CancellationToken ct = default);
    Task<IEnumerable<T>?> NetsuiteQuery<T>(string queryName, Dictionary<string, string>? parameters = null, int limit = 0, int offset = 0, CancellationToken ct = default);
    Task<NetSuiteResponse<T>?> NetsuiteQueryWithMetadata<T>(string queryName, Dictionary<string, string>? parameters = null, int limit = 0, int offset = 0, CancellationToken ct = default);
    Task<T> MakeRequest<T>(string url, string? reqBody, HttpMethod method, NetSuiteRequestKind? kind = null, NetSuiteRetryProfile profile = NetSuiteRetryProfile.Interactive, CancellationToken ct = default);
    Task<T> MakeRequestOAuth1<T>(string url, string? reqBody, HttpMethod method, NetSuiteRequestKind? kind = null, NetSuiteRetryProfile profile = NetSuiteRetryProfile.Interactive, CancellationToken ct = default);

    string GetRestAPIURI { get; }
    string GetRestletURI { get; }

    Task MarkPrintedAsync(string recordType, int recordId, CancellationToken ct = default) =>
        throw new NotSupportedException("Printed-status updates are not supported by this client.");
    Task MarkTripTicketPrintedAsync(int recordId, CancellationToken ct = default) =>
        throw new NotSupportedException("Trip Ticket printed-status updates are not supported by this client.");


    Task<bool> SaveTOItemFulfillment(List<PostTransferOrderDTO> Data);
    Task<bool> SaveReturnsItemFulfillment(List<PostReturnsDTO> Data);
    Task<bool> SaveVRAItemFulfillment(List<PostVendorReturnAuthorizationDTO> Data);

    Task<bool> UpdateTripTicket(PostTripTicketDTO Data, List<ItemFulfillmentDTO> RemovedIF, List<ItemFulfillmentDTO> AddedIF);
    Task<bool> CancelTripTicket(PostTripTicketDTO Data);
    Task<bool> SaveTripTicket(PostTripTicketDTO Data);

    Task<bool> SavePOItemReceipt(List<PostPurchaseOrderDTO> Data, int userId, string remarks);
    Task<bool> SaveTOItemReceipt(List<PostTransferOrderDTO> Data, int TONetsuiteOrderInternalId, int userId, string remarks);
    Task<bool> SaveReturnsItemReceipt(List<PostReturnsDTO> Data, int TONetsuiteOrderInternalId, int userId, string remarks);

    Task<bool> PatchInventoryCounting(List<PatchInventoryCountingDTO> Data);
    Task<bool> PostInventoryWorksheet(List<InventoryWorksheetLineDTO> Data, int Location, int Subsidiary, int? creatorEmployeeId = null);
}
