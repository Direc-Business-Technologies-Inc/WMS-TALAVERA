using Shared.Entities;
using Shared.Libraries.Utilities;
using System.Globalization;

namespace Web.BlazorServer.Components.Custom;

public enum PrintStatus
{
    ForPrinting,
    Printed,
    All
}

public static class PrintStatusFilter
{
    // All callers list NetSuite transactions under the alias t. Trip Tickets are
    // custom records and must not use this filter until their field is confirmed.
    private const string PrintCountColumn = "t.custbody_wms_print_count";

    public static void Apply(DataGridIntent intent, PrintStatus status,
        string approvalColumn = "t.custbody_dbti_custom_approval_status",
        IReadOnlyCollection<int>? printableApprovalStatuses = null)
    {
        ApplyApproval(intent, status, approvalColumn, printableApprovalStatuses);
        intent.Filters.RemoveAll(filter => filter.Property == PrintCountColumn ||
            filter.Filters?.Any(child => child.Property == PrintCountColumn) == true);

        if (status == PrintStatus.ForPrinting)
            intent.Filters.Add(DataGridFilterUtilities.Any(
                DataGridFilterUtilities.IsNull(PrintCountColumn),
                DataGridFilterUtilities.LessThanOrEqual(PrintCountColumn, 0)));
        else if (status == PrintStatus.Printed)
            intent.Filters.Add(DataGridFilterUtilities.GreaterThanOrEqual(PrintCountColumn, 1));
    }

    public static void ApplyApproval(DataGridIntent intent, PrintStatus status,
        string approvalColumn = "t.custbody_dbti_custom_approval_status",
        IReadOnlyCollection<int>? printableApprovalStatuses = null)
    {
        intent.Filters.RemoveAll(filter => filter.Property == approvalColumn);
        if (status == PrintStatus.ForPrinting)
        {
            if (printableApprovalStatuses is null)
                intent.Filters.Add(DataGridFilterUtilities.Equal(approvalColumn, NetSuiteApprovalStatus.Approved));
            else
                intent.Filters.Add(DataGridFilterUtilities.In(approvalColumn,
                    printableApprovalStatuses.Select(id => id.ToString(CultureInfo.InvariantCulture)).ToArray()));
        }
    }

    public static void ApplyDateRange(DataGridIntent intent, DateTime? start, DateTime? end, string property = "Date")
    {
        if (start.HasValue)
            intent.Filters.Add(DataGridFilterUtilities.GreaterThanOrEqual(property, start.Value.Date));
        if (end.HasValue)
            intent.Filters.Add(DataGridFilterUtilities.LessThan(property, end.Value.Date.AddDays(1)));
    }

    public static bool TryGetDateRange<T>(IEnumerable<T> rows, Func<T, DateTime?> date, out (DateTime Start, DateTime End) range)
    {
        var dates = rows.Select(date).Where(value => value.HasValue).Select(value => value!.Value.Date).ToArray();
        if (dates.Length == 0)
        {
            range = default;
            return false;
        }

        range = (dates.Min(), dates.Max());
        return true;
    }

}
