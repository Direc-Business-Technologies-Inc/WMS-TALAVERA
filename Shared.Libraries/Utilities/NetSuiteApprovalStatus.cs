namespace Shared.Libraries.Utilities;

public static class NetSuiteApprovalStatus
{
    // customlist_dbti_cr_approval_statuses: verified against the NetSuite list.
    // These IDs are unrelated to the local Domain ApprovalStatus enum.
    public const int Draft = 2;
    public const int Approved = 4;
    public const int PendingWarehouseManagerApproval = 19;
    public const int PendingAreaManagerApproval = 25;
}
