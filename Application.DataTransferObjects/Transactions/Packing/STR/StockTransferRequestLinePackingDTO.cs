namespace Application.DataTransferObjects.Transactions.Packing.STR;

public class StockTransferRequestLinePackingDTO
{
    public string ItemCode { get; set; } = string.Empty;
    public string ItemDescription { get; set; } = string.Empty;
    public string UoM { get; set; } = string.Empty;
    public string Warehouse { get; set; } = string.Empty;
    public decimal QuantityAvailable { get; set; }
    public decimal QuantityPlanned { get; set; }
    public decimal QuantityCommitted { get; set; }
    public decimal QuantityReceived { get; set; }
    public decimal QuantityBackOrdered { get; set; }
    public string IsClosed { get; set; } = string.Empty;
    public decimal QuantityAlreadyShipped { get; set; }
}
