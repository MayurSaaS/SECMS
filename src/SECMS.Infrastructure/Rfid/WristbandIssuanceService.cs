using Microsoft.Data.Sqlite;
using SECMS.Domain;
using SECMS.Infrastructure.Security;
using SECMS.Infrastructure.Storage;

namespace SECMS.Infrastructure.Rfid;

public sealed class WristbandIssuanceService
{
    private readonly SecmsDatabaseInitializer _db;
    private readonly IQrTokenService _qrService;

    public WristbandIssuanceService(SecmsDatabaseInitializer db, IQrTokenService qrService)
    {
        _db = db;
        _qrService = qrService;
    }

    public async Task<(bool Success, WristbandRecord? Wristband, SignedQrPayload? QrPayload, string? Error)> IssueByQrAsync(
        string qrToken,
        string? requestedTid,
        string counterId,
        CancellationToken ct = default)
    {
        if (!_qrService.TryValidateToken(qrToken, out var qrPayload, out var qrError) || qrPayload is null)
        {
            return (false, null, null, qrError ?? "Invalid QR token.");
        }

        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        // 1. Validate booking exists and is not already issued
        string? bookingStatus = null;
        await using (var bCmd = conn.CreateCommand())
        {
            bCmd.Transaction = tx;
            bCmd.CommandText = "SELECT status FROM bookings WHERE booking_id = $bid AND qr_jti = $jti LIMIT 1;";
            bCmd.Parameters.AddWithValue("$bid", qrPayload.BookingId);
            bCmd.Parameters.AddWithValue("$jti", qrPayload.Jti);
            bookingStatus = (await bCmd.ExecuteScalarAsync(ct))?.ToString();
        }

        if (bookingStatus is null)
        {
            return (false, null, qrPayload, $"Booking {qrPayload.BookingId} not found in core registry.");
        }

        if (!string.Equals(bookingStatus, BookingStatus.Booked.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return (false, null, qrPayload, $"QR already used or invalid state (Current status: {bookingStatus}).");
        }

        // 2. Pick specified TID or auto-select next sanitized InStock waterproof wristband
        string? chosenTid = null;
        if (string.IsNullOrWhiteSpace(requestedTid) || string.Equals(requestedTid, "AUTO", StringComparison.OrdinalIgnoreCase))
        {
            await using var pickCmd = conn.CreateCommand();
            pickCmd.Transaction = tx;
            pickCmd.CommandText = "SELECT tid FROM wristbands WHERE status = 'InStock' ORDER BY reuse_count ASC, tid ASC LIMIT 1;";
            chosenTid = (await pickCmd.ExecuteScalarAsync(ct))?.ToString();
        }
        else
        {
            await using var checkCmd = conn.CreateCommand();
            checkCmd.Transaction = tx;
            checkCmd.CommandText = "SELECT status FROM wristbands WHERE tid = $tid LIMIT 1;";
            checkCmd.Parameters.AddWithValue("$tid", requestedTid.Trim());
            var wbStatus = (await checkCmd.ExecuteScalarAsync(ct))?.ToString();
            if (wbStatus is null)
            {
                return (false, null, qrPayload, $"Wristband TID '{requestedTid}' is not registered in inventory.");
            }
            if (!string.Equals(wbStatus, WristbandStatus.InStock.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                return (false, null, qrPayload, $"Wristband TID '{requestedTid}' is not available (Status: {wbStatus}).");
            }
            chosenTid = requestedTid.Trim();
        }

        if (chosenTid is null)
        {
            return (false, null, qrPayload, "No sanitized waterproof wristbands left in stock. Sanitize returned bands or add inventory.");
        }

        var now = DateTimeOffset.UtcNow;
        var safeCounter = string.IsNullOrWhiteSpace(counterId) ? "COUNTER-01" : counterId.Trim();

        // 3. Atomic bind: wristband -> Active, booking -> Issued, insert binding history
        await using (var updWb = conn.CreateCommand())
        {
            updWb.Transaction = tx;
            updWb.CommandText = """
                UPDATE wristbands
                SET status = 'Active',
                    active_booking_id = $bid,
                    counter_id = $cid,
                    last_issued_at_utc = $now
                WHERE tid = $tid AND status = 'InStock';
                """;
            updWb.Parameters.AddWithValue("$bid", qrPayload.BookingId);
            updWb.Parameters.AddWithValue("$cid", safeCounter);
            updWb.Parameters.AddWithValue("$now", now.ToString("O"));
            updWb.Parameters.AddWithValue("$tid", chosenTid);
            if (await updWb.ExecuteNonQueryAsync(ct) == 0)
            {
                return (false, null, qrPayload, "Wristband concurrency conflict; please retry tap.");
            }
        }

        await using (var updBk = conn.CreateCommand())
        {
            updBk.Transaction = tx;
            updBk.CommandText = """
                UPDATE bookings
                SET status = 'Issued', issued_at_utc = $now
                WHERE booking_id = $bid AND status = 'Booked';
                """;
            updBk.Parameters.AddWithValue("$now", now.ToString("O"));
            updBk.Parameters.AddWithValue("$bid", qrPayload.BookingId);
            await updBk.ExecuteNonQueryAsync(ct);
        }

        await using (var insBind = conn.CreateCommand())
        {
            insBind.Transaction = tx;
            insBind.CommandText = """
                INSERT INTO wristband_bindings (binding_id, tid, booking_id, counter_id, issued_at_utc, released_at_utc)
                VALUES ($id, $tid, $bid, $cid, $now, NULL);
                """;
            insBind.Parameters.AddWithValue("$id", $"BND-{Guid.NewGuid():N}"[..16]);
            insBind.Parameters.AddWithValue("$tid", chosenTid);
            insBind.Parameters.AddWithValue("$bid", qrPayload.BookingId);
            insBind.Parameters.AddWithValue("$cid", safeCounter);
            insBind.Parameters.AddWithValue("$now", now.ToString("O"));
            await insBind.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);

        var wristband = await GetWristbandAsync(chosenTid, ct);
        return (true, wristband, qrPayload, null);
    }

    public async Task<(bool Success, WristbandRecord? Wristband, string? Error)> ReturnWristbandAsync(
        string tid,
        CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        string? bookingId = null;
        await using (var getCmd = conn.CreateCommand())
        {
            getCmd.Transaction = tx;
            getCmd.CommandText = "SELECT active_booking_id, status FROM wristbands WHERE tid = $tid LIMIT 1;";
            getCmd.Parameters.AddWithValue("$tid", tid.Trim());
            await using var r = await getCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                return (false, null, $"Wristband TID '{tid}' not found.");
            }
            var status = r.GetString(1);
            if (!string.Equals(status, WristbandStatus.Active.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                return (false, null, $"Wristband TID '{tid}' is not currently Active (Status: {status}).");
            }
            bookingId = r.IsDBNull(0) ? null : r.GetString(0);
        }

        var now = DateTimeOffset.UtcNow.ToString("O");
        await using (var updWb = conn.CreateCommand())
        {
            updWb.Transaction = tx;
            updWb.CommandText = """
                UPDATE wristbands
                SET status = 'Returned', active_booking_id = NULL, counter_id = NULL
                WHERE tid = $tid;
                """;
            updWb.Parameters.AddWithValue("$tid", tid.Trim());
            await updWb.ExecuteNonQueryAsync(ct);
        }

        await using (var updBind = conn.CreateCommand())
        {
            updBind.Transaction = tx;
            updBind.CommandText = """
                UPDATE wristband_bindings
                SET released_at_utc = $now
                WHERE tid = $tid AND released_at_utc IS NULL;
                """;
            updBind.Parameters.AddWithValue("$now", now);
            updBind.Parameters.AddWithValue("$tid", tid.Trim());
            await updBind.ExecuteNonQueryAsync(ct);
        }

        if (!string.IsNullOrWhiteSpace(bookingId))
        {
            await using var updBk = conn.CreateCommand();
            updBk.Transaction = tx;
            updBk.CommandText = "UPDATE bookings SET status = 'Completed' WHERE booking_id = $bid;";
            updBk.Parameters.AddWithValue("$bid", bookingId);
            await updBk.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return (true, await GetWristbandAsync(tid.Trim(), ct), null);
    }

    public async Task<int> SanitizeAndReprovisionAsync(string? tid, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        var now = DateTimeOffset.UtcNow.ToString("O");
        if (string.IsNullOrWhiteSpace(tid))
        {
            cmd.CommandText = """
                UPDATE wristbands
                SET status = 'InStock',
                    reuse_count = reuse_count + 1,
                    last_sanitized_at_utc = $now
                WHERE status IN ('Returned', 'Sanitizing');
                """;
        }
        else
        {
            cmd.CommandText = """
                UPDATE wristbands
                SET status = 'InStock',
                    reuse_count = reuse_count + 1,
                    last_sanitized_at_utc = $now
                WHERE tid = $tid AND status IN ('Returned', 'Sanitizing');
                """;
            cmd.Parameters.AddWithValue("$tid", tid.Trim());
        }

        cmd.Parameters.AddWithValue("$now", now);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<WristbandRecord?> GetWristbandAsync(string tid, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT tid, epc, batch_id, hardware_type, waterproof_rating, status, reuse_count,
                   active_booking_id, counter_id, last_issued_at_utc, last_sanitized_at_utc
            FROM wristbands
            WHERE tid = $tid
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$tid", tid);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadWristband(r) : null;
    }

    public async Task<IReadOnlyList<WristbandRecord>> ListWristbandsAsync(WristbandStatus? status = null, int limit = 120, CancellationToken ct = default)
    {
        var list = new List<WristbandRecord>();
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = status.HasValue
            ? """
              SELECT tid, epc, batch_id, hardware_type, waterproof_rating, status, reuse_count,
                     active_booking_id, counter_id, last_issued_at_utc, last_sanitized_at_utc
              FROM wristbands
              WHERE status = $status
              ORDER BY tid
              LIMIT $limit;
              """
            : """
              SELECT tid, epc, batch_id, hardware_type, waterproof_rating, status, reuse_count,
                     active_booking_id, counter_id, last_issued_at_utc, last_sanitized_at_utc
              FROM wristbands
              ORDER BY CASE status WHEN 'Active' THEN 0 WHEN 'Returned' THEN 1 WHEN 'InStock' THEN 2 ELSE 3 END, tid
              LIMIT $limit;
              """;
        if (status.HasValue)
        {
            cmd.Parameters.AddWithValue("$status", status.Value.ToString());
        }
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(ReadWristband(r));
        }

        return list;
    }

    public async Task<object?> LocateVisitorLastSeenAsync(string query, string actor, string purpose, CancellationToken ct = default)
    {
        var trimmed = query.Trim();
        string? tid = null;
        string? bookingId = null;

        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);

        if (trimmed.StartsWith("BKG-", StringComparison.OrdinalIgnoreCase))
        {
            bookingId = trimmed;
            await using var findCmd = conn.CreateCommand();
            findCmd.CommandText = "SELECT tid FROM wristband_bindings WHERE booking_id = $bid ORDER BY issued_at_utc DESC LIMIT 1;";
            findCmd.Parameters.AddWithValue("$bid", bookingId);
            tid = (await findCmd.ExecuteScalarAsync(ct))?.ToString();
        }
        else
        {
            tid = trimmed;
            await using var bCmd = conn.CreateCommand();
            bCmd.CommandText = "SELECT booking_id FROM wristband_bindings WHERE tid = $tid ORDER BY issued_at_utc DESC LIMIT 1;";
            bCmd.Parameters.AddWithValue("$tid", tid);
            bookingId = (await bCmd.ExecuteScalarAsync(ct))?.ToString();
        }

        if (string.IsNullOrWhiteSpace(tid))
        {
            return null;
        }

        // Audit every emergency/locator lookup in the PII Vault audit log
        await using (var piiConn = new SqliteConnection(_db.PiiVaultConnectionString))
        {
            await piiConn.OpenAsync(ct);
            await AesGcmPiiVaultService.WriteAuditAsync(
                piiConn, actor, "LOCATE_WRISTBAND_LAST_SEEN", "Wristband", tid, purpose, "SUCCESS", ct);
        }

        await using var moveCmd = conn.CreateCommand();
        moveCmd.CommandText = """
            SELECT m.event_id, m.event_time_utc, m.zone_id, z.name, m.gate_id, m.direction, m.slot_id, m.visitor_category
            FROM movement_events m
            LEFT JOIN venue_zones z ON z.zone_id = m.zone_id
            WHERE m.tid = $tid
            ORDER BY m.event_time_utc DESC
            LIMIT 10;
            """;
        moveCmd.Parameters.AddWithValue("$tid", tid);

        var trail = new List<object>();
        await using var r = await moveCmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            trail.Add(new
            {
                eventId = r.GetString(0),
                eventTimeUtc = r.GetString(1),
                zoneId = r.GetString(2),
                zoneName = r.IsDBNull(3) ? r.GetString(2) : r.GetString(3),
                gateId = r.GetString(4),
                direction = r.GetString(5),
                slotId = r.GetString(6),
                visitorCategory = r.GetString(7)
            });
        }

        return new
        {
            tid,
            bookingId,
            lastSeen = trail.FirstOrDefault(),
            recentTrail = trail
        };
    }

    private static WristbandRecord ReadWristband(SqliteDataReader r) =>
        new(
            r.GetString(0),
            r.GetString(1),
            r.GetString(2),
            r.GetString(3),
            r.GetString(4),
            Enum.Parse<WristbandStatus>(r.GetString(5)),
            r.GetInt32(6),
            r.IsDBNull(7) ? null : r.GetString(7),
            r.IsDBNull(8) ? null : r.GetString(8),
            r.IsDBNull(9) ? null : DateTimeOffset.Parse(r.GetString(9)),
            r.IsDBNull(10) ? null : DateTimeOffset.Parse(r.GetString(10)));
}
