namespace Entities.Constants;

/// <summary>Overall Ceph status as returned by Proxmox ("ceph status", health.status field).</summary>
public static class CephHealth
{
    public const string Ok = "HEALTH_OK";
    public const string Warn = "HEALTH_WARN";
    public const string Err = "HEALTH_ERR";
}
