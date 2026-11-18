using System.Text.Json.Serialization;

namespace Integration.NS.DataTransferObjects.SupplierReturn;

public sealed class BulkFulfillmentReturnIds
{
    [JsonPropertyName("custrecord_bf_return_to_supplier_ids")]
    public string? ReturnIds { get; set; }
}
