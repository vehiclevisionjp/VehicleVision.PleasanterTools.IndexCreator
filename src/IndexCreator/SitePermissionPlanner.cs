namespace VehicleVision.PleasanterTools.IndexCreator;

public static class SitePermissionPlanner
{
    public static IndexSpec Candidate { get; } = new("Sites", [new("TenantId"), new("InheritPermission"), new("SiteId")], 0)
    {
        ManagementPurpose = "InheritPermission"
    };
}
