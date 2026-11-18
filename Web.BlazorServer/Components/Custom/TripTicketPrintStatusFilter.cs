using Shared.Entities;
using Shared.Libraries.Utilities;

namespace Web.BlazorServer.Components.Custom;

public static class TripTicketPrintStatusFilter
{
    public const string PrintCountColumn = "tt.custrecord_trt_print_count";

    public static void Apply(DataGridIntent intent, PrintStatus status)
    {
        intent.Filters.RemoveAll(filter => filter.Property == PrintCountColumn ||
            filter.Filters?.Any(child => child.Property == PrintCountColumn) == true);
        if (status == PrintStatus.ForPrinting)
            intent.Filters.Add(DataGridFilterUtilities.Any(
                DataGridFilterUtilities.IsNull(PrintCountColumn),
                DataGridFilterUtilities.LessThanOrEqual(PrintCountColumn, 0)));
        else if (status == PrintStatus.Printed)
            intent.Filters.Add(DataGridFilterUtilities.GreaterThanOrEqual(PrintCountColumn, 1));
    }
}
