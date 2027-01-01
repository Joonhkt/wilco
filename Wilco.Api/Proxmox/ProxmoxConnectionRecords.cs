using System.Globalization;
using Wilco.Api.Data;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Proxmox;

/// <summary>Connection of a saved datacenter: the core reads the database, the connector only receives <see cref="ProxmoxConnection" />.</summary>
internal static class ProxmoxConnectionRecords
{
    extension(ProxmoxConnection)
    {
        public static ProxmoxConnection From(DatacenterRecord record) => new()
        {
            DatacenterId = record.Id,
            DatacenterName = record.Name,
            ApiUrl = record.ApiUrl,
            FallbackUrls = record.FallbackUrls,
            TokenId = record.TokenId,
            TokenSecret = record.TokenSecret,
            VerifyTls = record.VerifyTls,
            TlsFingerprint = record.TlsFingerprint,
            TlsCaCertificate = record.TlsCaCertificate,
            Protection = record.Protection,
            Kind = record.Kind,
            CacheKey = CacheKeyOf(record)
        };
    }

    /// <summary>
    ///     "id|modification ticks" key, to the microsecond: the record kept in memory after saving it (100 ns) and the same one
    ///     read back from PostgreSQL (µs) give the same key, otherwise the first one passes for more recent and the state of the entry nodes is lost.
    /// </summary>
    internal static string CacheKeyOf(DatacenterRecord record) =>
        record.Id + "|" + VersionOf(record).ToString(CultureInfo.InvariantCulture);

    /// <summary>Date of the last change of a record, in ticks, to the microsecond that PostgreSQL keeps.</summary>
    internal static long VersionOf(DatacenterRecord record) => record.UpdatedAt.UtcTicks - record.UpdatedAt.UtcTicks % TimeSpan.TicksPerMicrosecond;
}
