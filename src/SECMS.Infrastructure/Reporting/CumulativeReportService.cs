using System.Text;
using Microsoft.Data.Sqlite;
using SECMS.Domain;
using SECMS.Infrastructure.Storage;
using SECMS.Infrastructure.Tracking;

namespace SECMS.Infrastructure.Reporting;

public sealed class CumulativeReportService
{
    private readonly SecmsDatabaseInitializer _db;
    private readonly RfidEdgeIngestionService _ingestion;

    public CumulativeReportService(SecmsDatabaseInitializer db, RfidEdgeIngestionService ingestion)
    {
        _db = db;
        _ingestion = ingestion;
    }

    public async Task<CumulativeReportSummary> BuildCumulativeSummaryAsync(CancellationToken ct = default)
    {
        long totalRegistrations = 0;
        await using (var piiConn = new SqliteConnection(_db.PiiVaultConnectionString))
        {
            await piiConn.OpenAsync(ct);
            await using var cmd = piiConn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(1) FROM pii_vault;";
            totalRegistrations = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        }

        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);

        long totalBookings = 0, domestic = 0, nri = 0;
        await using (var bCmd = conn.CreateCommand())
        {
            bCmd.CommandText = """
                SELECT COUNT(1),
                       SUM(CASE WHEN visitor_category = 'Domestic' THEN 1 ELSE 0 END),
                       SUM(CASE WHEN visitor_category = 'Nri' THEN 1 ELSE 0 END)
                FROM bookings;
                """;
            await using var r = await bCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                totalBookings = r.IsDBNull(0) ? 0 : r.GetInt64(0);
                domestic = r.IsDBNull(1) ? 0 : r.GetInt64(1);
                nri = r.IsDBNull(2) ? 0 : r.GetInt64(2);
            }
        }

        long totalBands = 0, activeBands = 0, returnedBands = 0, sanitizedBands = 0, totalReuses = 0;
        await using (var wCmd = conn.CreateCommand())
        {
            wCmd.CommandText = """
                SELECT COUNT(1),
                       SUM(CASE WHEN status = 'Active' THEN 1 ELSE 0 END),
                       SUM(CASE WHEN status = 'Returned' THEN 1 ELSE 0 END),
                       SUM(CASE WHEN last_sanitized_at_utc IS NOT NULL THEN 1 ELSE 0 END),
                       COALESCE(SUM(reuse_count), 0)
                FROM wristbands;
                """;
            await using var r = await wCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                totalBands = r.IsDBNull(0) ? 0 : r.GetInt64(0);
                activeBands = r.IsDBNull(1) ? 0 : r.GetInt64(1);
                returnedBands = r.IsDBNull(2) ? 0 : r.GetInt64(2);
                sanitizedBands = r.IsDBNull(3) ? 0 : r.GetInt64(3);
                totalReuses = r.IsDBNull(4) ? 0 : r.GetInt64(4);
            }
        }

        long totalMovements = 0;
        await using (var mCmd = conn.CreateCommand())
        {
            mCmd.CommandText = "SELECT COUNT(1) FROM movement_events;";
            totalMovements = Convert.ToInt64(await mCmd.ExecuteScalarAsync(ct));
        }

        var hourlyIssuance = new Dictionary<string, long>();
        await using (var hiCmd = conn.CreateCommand())
        {
            hiCmd.CommandText = """
                SELECT substr(issued_at_utc, 1, 13) || ':00' AS hr, COUNT(1)
                FROM bookings
                WHERE issued_at_utc IS NOT NULL
                GROUP BY hr
                ORDER BY hr DESC
                LIMIT 24;
                """;
            await using var r = await hiCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                hourlyIssuance[r.GetString(0)] = r.GetInt64(1);
            }
        }

        var hourlyMovements = new Dictionary<string, long>();
        await using (var hmCmd = conn.CreateCommand())
        {
            hmCmd.CommandText = """
                SELECT substr(event_time_utc, 1, 13) || ':00' AS hr, COUNT(1)
                FROM movement_events
                GROUP BY hr
                ORDER BY hr DESC
                LIMIT 24;
                """;
            await using var r = await hmCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                hourlyMovements[r.GetString(0)] = r.GetInt64(1);
            }
        }

        var zones = _ingestion.GetLiveZoneSnapshots();
        var activeHeadcount = zones.Sum(z => (long)z.CurrentOccupancy);

        return new CumulativeReportSummary(
            DateTimeOffset.UtcNow,
            totalRegistrations,
            totalBookings,
            domestic,
            nri,
            totalBands,
            activeBands,
            returnedBands,
            sanitizedBands,
            totalReuses,
            totalMovements,
            activeHeadcount,
            zones,
            hourlyIssuance,
            hourlyMovements);
    }

    public async Task<string> ExportCumulativeCsvAsync(CancellationToken ct = default)
    {
        var summary = await BuildCumulativeSummaryAsync(ct);
        var sb = new StringBuilder();
        sb.AppendLine("SECMS Cumulative Crowd & Wristband Report (Zero-PII DPDP Compliant)");
        sb.AppendLine($"GeneratedAtUtc,{summary.GeneratedAtUtc:O}");
        sb.AppendLine($"TotalRegistrations,{summary.TotalRegistrations}");
        sb.AppendLine($"TotalBookings,{summary.TotalBookings}");
        sb.AppendLine($"DomesticBookings,{summary.DomesticBookings}");
        sb.AppendLine($"NriBookings,{summary.NriBookings}");
        sb.AppendLine($"TotalWristbandsInPool,{summary.TotalWristbandsInPool}");
        sb.AppendLine($"ActiveWristbands,{summary.ActiveWristbands}");
        sb.AppendLine($"ReturnedWristbands,{summary.ReusableReturnedCount}");
        sb.AppendLine($"TotalReuseCycles,{summary.TotalReuseCycles}");
        sb.AppendLine($"TotalMovementEvents,{summary.TotalMovementEvents}");
        sb.AppendLine($"ActiveCrowdHeadcount,{summary.ActiveCrowdHeadcount}");
        sb.AppendLine();
        sb.AppendLine("ZoneId,ZoneName,CurrentOccupancy,MaxCapacity,OccupancyPercent,AlertLevel,TotalIn,TotalOut");
        foreach (var z in summary.Zones)
        {
            sb.AppendLine($"{z.ZoneId},\"{z.ZoneName}\",{z.CurrentOccupancy},{z.MaxCapacity},{z.OccupancyPercent},{z.AlertLevel},{z.TotalIn},{z.TotalOut}");
        }
        return sb.ToString();
    }
}
