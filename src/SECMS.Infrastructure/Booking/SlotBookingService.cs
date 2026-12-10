using Microsoft.Data.Sqlite;
using SECMS.Domain;
using SECMS.Infrastructure.Storage;

namespace SECMS.Infrastructure.Booking;

public sealed class SlotBookingService
{
    private readonly SecmsDatabaseInitializer _db;
    private readonly IQrTokenService _qrService;

    public SlotBookingService(SecmsDatabaseInitializer db, IQrTokenService qrService)
    {
        _db = db;
        _qrService = qrService;
    }

    public async Task<IReadOnlyList<TimeSlot>> GetSlotsAsync(DateOnly? visitDate = null, CancellationToken ct = default)
    {
        var list = new List<TimeSlot>();
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        if (visitDate.HasValue)
        {
            cmd.CommandText = """
                SELECT slot_id, visit_date, window_label, gate_code, total_capacity, reserved_count
                FROM time_slots
                WHERE visit_date = $date
                ORDER BY slot_id;
                """;
            cmd.Parameters.AddWithValue("$date", visitDate.Value.ToString("yyyy-MM-dd"));
        }
        else
        {
            cmd.CommandText = """
                SELECT slot_id, visit_date, window_label, gate_code, total_capacity, reserved_count
                FROM time_slots
                ORDER BY slot_id
                LIMIT 50;
                """;
        }

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new TimeSlot(
                r.GetString(0),
                DateOnly.Parse(r.GetString(1)),
                r.GetString(2),
                r.GetString(3),
                r.GetInt32(4),
                r.GetInt32(5)));
        }

        return list;
    }

    public async Task<(bool Success, BookingRecord? Booking, string? Error)> CreateBookingAsync(
        string personTokenId,
        VisitorCategory category,
        string slotId,
        string? groupId = null,
        CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        // 1. Check duplicate active booking for same person + slot
        await using (var dupCmd = conn.CreateCommand())
        {
            dupCmd.Transaction = tx;
            dupCmd.CommandText = """
                SELECT booking_id, person_token_id, visitor_category, group_id, slot_id, visit_date, gate_code,
                       qr_jti, signed_qr_token, status, created_at_utc, issued_at_utc
                FROM bookings
                WHERE person_token_id = $pid AND slot_id = $sid AND status IN ('Booked', 'Issued')
                LIMIT 1;
                """;
            dupCmd.Parameters.AddWithValue("$pid", personTokenId);
            dupCmd.Parameters.AddWithValue("$sid", slotId);
            await using var r = await dupCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                return (true, ReadBooking(r), null);
            }
        }

        // 2. Atomic capacity check & increment (SQLite atomic UPDATE; Redis Lua DECR in 1.5Cr/day prod)
        string? visitDateStr = null;
        string? gateCode = null;
        await using (var slotCmd = conn.CreateCommand())
        {
            slotCmd.Transaction = tx;
            slotCmd.CommandText = """
                UPDATE time_slots
                SET reserved_count = reserved_count + 1
                WHERE slot_id = $sid AND reserved_count < total_capacity;
                """;
            slotCmd.Parameters.AddWithValue("$sid", slotId);
            var updated = await slotCmd.ExecuteNonQueryAsync(ct);
            if (updated == 0)
            {
                return (false, null, "Selected date/time slot is either full or does not exist.");
            }
        }

        await using (var fetchSlot = conn.CreateCommand())
        {
            fetchSlot.Transaction = tx;
            fetchSlot.CommandText = "SELECT visit_date, gate_code FROM time_slots WHERE slot_id = $sid;";
            fetchSlot.Parameters.AddWithValue("$sid", slotId);
            await using var sr = await fetchSlot.ExecuteReaderAsync(ct);
            if (await sr.ReadAsync(ct))
            {
                visitDateStr = sr.GetString(0);
                gateCode = sr.GetString(1);
            }
        }

        if (visitDateStr is null || gateCode is null)
        {
            return (false, null, "Slot metadata lookup failed.");
        }

        var visitDate = DateOnly.Parse(visitDateStr);
        var bookingId = $"BKG-{visitDate:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var jti = $"QR-{Guid.NewGuid().ToString("N")[..12].ToUpperInvariant()}";
        var now = DateTimeOffset.UtcNow;

        var draft = new BookingRecord(
            bookingId,
            personTokenId,
            category,
            string.IsNullOrWhiteSpace(groupId) ? null : groupId.Trim().ToUpperInvariant(),
            slotId,
            visitDate,
            gateCode,
            jti,
            string.Empty,
            BookingStatus.Booked,
            now,
            null);

        var expiresAt = new DateTimeOffset(visitDate.ToDateTime(new TimeOnly(23, 59, 59)), TimeSpan.FromHours(5.5));
        if (expiresAt < now.AddHours(12))
        {
            expiresAt = now.AddHours(24);
        }

        var (signedToken, _) = _qrService.CreateSignedToken(draft, expiresAt);
        var finalRecord = draft with { SignedQrToken = signedToken };

        await using (var insCmd = conn.CreateCommand())
        {
            insCmd.Transaction = tx;
            insCmd.CommandText = """
                INSERT INTO bookings (
                    booking_id, person_token_id, visitor_category, group_id, slot_id, visit_date,
                    gate_code, qr_jti, signed_qr_token, status, created_at_utc, issued_at_utc)
                VALUES ($bid, $pid, $cat, $gid, $sid, $vdate, $gate, $jti, $token, $status, $created, NULL);
                """;
            insCmd.Parameters.AddWithValue("$bid", finalRecord.BookingId);
            insCmd.Parameters.AddWithValue("$pid", finalRecord.PersonTokenId);
            insCmd.Parameters.AddWithValue("$cat", finalRecord.VisitorCategory.ToString());
            insCmd.Parameters.AddWithValue("$gid", finalRecord.GroupId ?? (object)DBNull.Value);
            insCmd.Parameters.AddWithValue("$sid", finalRecord.SlotId);
            insCmd.Parameters.AddWithValue("$vdate", finalRecord.VisitDate.ToString("yyyy-MM-dd"));
            insCmd.Parameters.AddWithValue("$gate", finalRecord.GateCode);
            insCmd.Parameters.AddWithValue("$jti", finalRecord.QrJti);
            insCmd.Parameters.AddWithValue("$token", finalRecord.SignedQrToken);
            insCmd.Parameters.AddWithValue("$status", finalRecord.Status.ToString());
            insCmd.Parameters.AddWithValue("$created", finalRecord.CreatedAtUtc.ToString("O"));
            await insCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return (true, finalRecord, null);
    }

    public async Task<BookingRecord?> GetBookingAsync(string bookingId, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT booking_id, person_token_id, visitor_category, group_id, slot_id, visit_date, gate_code,
                   qr_jti, signed_qr_token, status, created_at_utc, issued_at_utc
            FROM bookings
            WHERE booking_id = $bid
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$bid", bookingId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadBooking(r) : null;
    }

    public async Task<IReadOnlyList<BookingRecord>> GetRecentBookingsAsync(int limit = 50, CancellationToken ct = default)
    {
        var list = new List<BookingRecord>();
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT booking_id, person_token_id, visitor_category, group_id, slot_id, visit_date, gate_code,
                   qr_jti, signed_qr_token, status, created_at_utc, issued_at_utc
            FROM bookings
            ORDER BY created_at_utc DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 200));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(ReadBooking(r));
        }
        return list;
    }

    internal static BookingRecord ReadBooking(SqliteDataReader r) =>
        new(
            r.GetString(0),
            r.GetString(1),
            Enum.Parse<VisitorCategory>(r.GetString(2)),
            r.IsDBNull(3) ? null : r.GetString(3),
            r.GetString(4),
            DateOnly.Parse(r.GetString(5)),
            r.GetString(6),
            r.GetString(7),
            r.GetString(8),
            Enum.Parse<BookingStatus>(r.GetString(9)),
            DateTimeOffset.Parse(r.GetString(10)),
            r.IsDBNull(11) ? null : DateTimeOffset.Parse(r.GetString(11)));
}
