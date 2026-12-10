using Microsoft.Data.Sqlite;
using SECMS.Domain;
using SECMS.Infrastructure.Booking;
using SECMS.Infrastructure.Security;
using SECMS.Infrastructure.Storage;
using SECMS.Infrastructure.Tracking;

namespace SECMS.Infrastructure.Admin;

public sealed class AdminMasterService
{
    private readonly SecmsDatabaseInitializer _db;
    private readonly IPiiVaultService _piiVault;
    private readonly RfidEdgeIngestionService _ingestion;

    public AdminMasterService(
        SecmsDatabaseInitializer db,
        IPiiVaultService piiVault,
        RfidEdgeIngestionService ingestion)
    {
        _db = db;
        _piiVault = piiVault;
        _ingestion = ingestion;
    }

    public async Task<IReadOnlyList<VenueZone>> ListZonesAsync(CancellationToken ct = default)
    {
        var list = new List<VenueZone>();
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT zone_id, name, max_capacity, warning_threshold_pct, critical_threshold_pct, entry_stopped, entry_stop_reason FROM venue_zones ORDER BY zone_id;";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new VenueZone(
                r.GetString(0),
                r.GetString(1),
                r.GetInt32(2),
                r.GetInt32(3),
                r.GetInt32(4),
                r.GetInt32(5) == 1,
                r.IsDBNull(6) ? null : r.GetString(6)));
        }
        return list;
    }

    public async Task<VenueZone> UpsertZoneAsync(VenueZone zone, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO venue_zones (zone_id, name, max_capacity, warning_threshold_pct, critical_threshold_pct, entry_stopped, entry_stop_reason)
            VALUES ($id, $name, $cap, $warn, $crit, $stop, $reason)
            ON CONFLICT(zone_id) DO UPDATE SET
                name = excluded.name,
                max_capacity = excluded.max_capacity,
                warning_threshold_pct = excluded.warning_threshold_pct,
                critical_threshold_pct = excluded.critical_threshold_pct,
                entry_stopped = excluded.entry_stopped,
                entry_stop_reason = excluded.entry_stop_reason;
            """;
        cmd.Parameters.AddWithValue("$id", zone.ZoneId.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("$name", zone.Name.Trim());
        cmd.Parameters.AddWithValue("$cap", Math.Max(1, zone.MaxCapacity));
        cmd.Parameters.AddWithValue("$warn", Math.Clamp(zone.WarningThresholdPct, 10, 98));
        cmd.Parameters.AddWithValue("$crit", Math.Clamp(zone.CriticalThresholdPct, 20, 100));
        cmd.Parameters.AddWithValue("$stop", zone.EntryStopped ? 1 : 0);
        cmd.Parameters.AddWithValue("$reason", zone.EntryStopped ? (zone.EntryStopReason ?? "Admin Configured Hold") : (object)DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);

        await _ingestion.ReloadZonesAndGatesAsync(ct);
        return zone;
    }

    public async Task<bool> DeleteZoneAsync(string zoneId, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM venue_zones WHERE zone_id = $id;";
        cmd.Parameters.AddWithValue("$id", zoneId.Trim().ToUpperInvariant());
        var rows = await cmd.ExecuteNonQueryAsync(ct);
        if (rows > 0)
        {
            await _ingestion.ReloadZonesAndGatesAsync(ct);
        }
        return rows > 0;
    }

    public async Task<IReadOnlyList<RfidGate>> ListGatesAsync(CancellationToken ct = default)
    {
        var list = new List<RfidGate>();
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT gate_id, zone_id, name, default_direction, reader_protocol FROM rfid_gates ORDER BY gate_id;";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var dir = Enum.TryParse<MovementDirection>(r.GetString(3), true, out var d) ? d : MovementDirection.In;
            list.Add(new RfidGate(r.GetString(0), r.GetString(1), r.GetString(2), dir, r.GetString(4)));
        }
        return list;
    }

    public async Task<bool> DeleteGateAsync(string gateId, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM rfid_gates WHERE gate_id = $id;";
        cmd.Parameters.AddWithValue("$id", gateId.Trim().ToUpperInvariant());
        var rows = await cmd.ExecuteNonQueryAsync(ct);
        if (rows > 0)
        {
            await _ingestion.ReloadZonesAndGatesAsync(ct);
        }
        return rows > 0;
    }

    public async Task<RfidGate> UpsertGateAsync(RfidGate gate, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO rfid_gates (gate_id, zone_id, name, default_direction, reader_protocol)
            VALUES ($gid, $zid, $name, $dir, $proto)
            ON CONFLICT(gate_id) DO UPDATE SET
                zone_id = excluded.zone_id,
                name = excluded.name,
                default_direction = excluded.default_direction,
                reader_protocol = excluded.reader_protocol;
            """;
        cmd.Parameters.AddWithValue("$gid", gate.GateId.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("$zid", gate.ZoneId.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("$name", gate.Name.Trim());
        cmd.Parameters.AddWithValue("$dir", gate.DefaultDirection.ToString());
        cmd.Parameters.AddWithValue("$proto", string.IsNullOrWhiteSpace(gate.ReaderProtocol) ? "LLRP-UHF-Gen2" : gate.ReaderProtocol.Trim());
        await cmd.ExecuteNonQueryAsync(ct);

        await _ingestion.ReloadZonesAndGatesAsync(ct);
        return gate;
    }

    public async Task<TimeSlot> UpsertSlotAsync(string slotId, DateOnly visitDate, string windowLabel, string gateCode, int totalCapacity, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO time_slots (slot_id, visit_date, window_label, gate_code, total_capacity, reserved_count)
            VALUES ($id, $date, $label, $gate, $cap, 0)
            ON CONFLICT(slot_id) DO UPDATE SET
                visit_date = excluded.visit_date,
                window_label = excluded.window_label,
                gate_code = excluded.gate_code,
                total_capacity = excluded.total_capacity;
            """;
        cmd.Parameters.AddWithValue("$id", slotId.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("$date", visitDate.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$label", windowLabel.Trim());
        cmd.Parameters.AddWithValue("$gate", gateCode.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("$cap", Math.Max(1, totalCapacity));
        await cmd.ExecuteNonQueryAsync(ct);

        return new TimeSlot(slotId.Trim().ToUpperInvariant(), visitDate, windowLabel.Trim(), gateCode.Trim().ToUpperInvariant(), totalCapacity, 0);
    }

    public async Task<IReadOnlyList<TimeSlot>> ListAllSlotsAsync(CancellationToken ct = default)
    {
        var list = new List<TimeSlot>();
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT slot_id, visit_date, window_label, gate_code, total_capacity, reserved_count FROM time_slots ORDER BY visit_date DESC, slot_id;";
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

    public async Task<(bool Success, string? Error)> DeleteSlotAsync(string slotId, CancellationToken ct = default)
    {
        var id = slotId.Trim().ToUpperInvariant();
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);

        await using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = "SELECT COUNT(1) FROM bookings WHERE slot_id = $id;";
            checkCmd.Parameters.AddWithValue("$id", id);
            if (Convert.ToInt64(await checkCmd.ExecuteScalarAsync(ct)) > 0)
            {
                return (false, "Cannot delete a time slot that already has visitor bookings.");
            }
        }

        await using var delCmd = conn.CreateCommand();
        delCmd.CommandText = "DELETE FROM time_slots WHERE slot_id = $id;";
        delCmd.Parameters.AddWithValue("$id", id);
        var rows = await delCmd.ExecuteNonQueryAsync(ct);
        return rows > 0 ? (true, null) : (false, "Time slot not found.");
    }

    public async Task<int> ProvisionWristbandBatchAsync(string batchId, int count, string hardwareType, string waterproofRating, CancellationToken ct = default)
    {
        var safeCount = Math.Clamp(count, 1, 5000);
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        var added = 0;
        var prefix = DateTimeOffset.UtcNow.ToString("HHmmss");
        var sanitizedAt = DateTimeOffset.UtcNow.ToString("O");

        for (var i = 1; i <= safeCount; i++)
        {
            var tid = $"E2801170{prefix}{i:D4}";
            var epc = $"3034257B{prefix}{i:D6}";
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR IGNORE INTO wristbands (tid, epc, batch_id, hardware_type, waterproof_rating, status, reuse_count, last_sanitized_at_utc)
                VALUES ($tid, $epc, $batch, $hw, $wp, 'InStock', 0, $san);
                """;
            cmd.Parameters.AddWithValue("$tid", tid);
            cmd.Parameters.AddWithValue("$epc", epc);
            cmd.Parameters.AddWithValue("$batch", string.IsNullOrWhiteSpace(batchId) ? $"BATCH-{prefix}" : batchId.Trim());
            cmd.Parameters.AddWithValue("$hw", string.IsNullOrWhiteSpace(hardwareType) ? "UHF-Gen2v2+NFC-Dual" : hardwareType.Trim());
            cmd.Parameters.AddWithValue("$wp", string.IsNullOrWhiteSpace(waterproofRating) ? "IP68-Waterproof" : waterproofRating.Trim());
            cmd.Parameters.AddWithValue("$san", sanitizedAt);
            added += await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return added;
    }

    public async Task<IReadOnlyList<EventMaster>> ListEventsAsync(CancellationToken ct = default)
    {
        var list = new List<EventMaster>();
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT event_id, title, description, event_dates, venue_name, venue_address,
                   venue_size, venue_highlights, expected_footfall, floor_plan_notes,
                   floor_plan_image_url, is_active, updated_at_utc,
                   event_area_1_name, event_area_2_name, event_area_3_name,
                   food_counter_1_name, food_counter_2_name, food_counter_3_name
            FROM event_masters
            ORDER BY is_active DESC, updated_at_utc DESC;
            """;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(ReadEvent(r));
        }
        return list;
    }

    public async Task<EventMaster?> GetActiveEventAsync(CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT event_id, title, description, event_dates, venue_name, venue_address,
                   venue_size, venue_highlights, expected_footfall, floor_plan_notes,
                   floor_plan_image_url, is_active, updated_at_utc,
                   event_area_1_name, event_area_2_name, event_area_3_name,
                   food_counter_1_name, food_counter_2_name, food_counter_3_name
            FROM event_masters
            ORDER BY is_active DESC, updated_at_utc DESC
            LIMIT 1;
            """;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadEvent(r) : null;
    }

    public async Task<EventMaster> UpsertEventAsync(EventMaster ev, CancellationToken ct = default)
    {
        var eventId = string.IsNullOrWhiteSpace(ev.EventId)
            ? $"EVT-{DateTimeOffset.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}"
            : ev.EventId.Trim().ToUpperInvariant();
        var now = DateTimeOffset.UtcNow;

        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        if (ev.IsActive)
        {
            await using var clearCmd = conn.CreateCommand();
            clearCmd.Transaction = tx;
            clearCmd.CommandText = "UPDATE event_masters SET is_active = 0;";
            await clearCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO event_masters (
                    event_id, title, description, event_dates, venue_name, venue_address,
                    venue_size, venue_highlights, expected_footfall, floor_plan_notes,
                    floor_plan_image_url, is_active, updated_at_utc,
                    event_area_1_name, event_area_2_name, event_area_3_name,
                    food_counter_1_name, food_counter_2_name, food_counter_3_name)
                VALUES ($id, $title, $desc, $dates, $vname, $vaddr, $vsize, $vhigh, $foot, $fpnotes, $fpimg, $active, $now,
                        $ea1, $ea2, $ea3, $fc1, $fc2, $fc3)
                ON CONFLICT(event_id) DO UPDATE SET
                    title = excluded.title,
                    description = excluded.description,
                    event_dates = excluded.event_dates,
                    venue_name = excluded.venue_name,
                    venue_address = excluded.venue_address,
                    venue_size = excluded.venue_size,
                    venue_highlights = excluded.venue_highlights,
                    expected_footfall = excluded.expected_footfall,
                    floor_plan_notes = excluded.floor_plan_notes,
                    floor_plan_image_url = excluded.floor_plan_image_url,
                    is_active = excluded.is_active,
                    updated_at_utc = excluded.updated_at_utc,
                    event_area_1_name = excluded.event_area_1_name,
                    event_area_2_name = excluded.event_area_2_name,
                    event_area_3_name = excluded.event_area_3_name,
                    food_counter_1_name = excluded.food_counter_1_name,
                    food_counter_2_name = excluded.food_counter_2_name,
                    food_counter_3_name = excluded.food_counter_3_name;
                """;
            cmd.Parameters.AddWithValue("$id", eventId);
            cmd.Parameters.AddWithValue("$title", ev.Title.Trim());
            cmd.Parameters.AddWithValue("$desc", ev.Description.Trim());
            cmd.Parameters.AddWithValue("$dates", ev.EventDates.Trim());
            cmd.Parameters.AddWithValue("$vname", ev.VenueName.Trim());
            cmd.Parameters.AddWithValue("$vaddr", ev.VenueAddress.Trim());
            cmd.Parameters.AddWithValue("$vsize", ev.VenueSize.Trim());
            cmd.Parameters.AddWithValue("$vhigh", ev.VenueHighlights.Trim());
            cmd.Parameters.AddWithValue("$foot", ev.ExpectedFootfall.Trim());
            cmd.Parameters.AddWithValue("$fpnotes", ev.FloorPlanNotes.Trim());
            cmd.Parameters.AddWithValue("$fpimg", string.IsNullOrWhiteSpace(ev.FloorPlanImageUrl) ? (object)DBNull.Value : ev.FloorPlanImageUrl.Trim());
            cmd.Parameters.AddWithValue("$active", ev.IsActive ? 1 : 0);
            cmd.Parameters.AddWithValue("$now", now.ToString("O"));
            cmd.Parameters.AddWithValue("$ea1", string.IsNullOrWhiteSpace(ev.EventArea1Name) ? "Main Stage & Keynote Arena" : ev.EventArea1Name.Trim());
            cmd.Parameters.AddWithValue("$ea2", string.IsNullOrWhiteSpace(ev.EventArea2Name) ? "Tech Pods & Innovation Hub" : ev.EventArea2Name.Trim());
            cmd.Parameters.AddWithValue("$ea3", string.IsNullOrWhiteSpace(ev.EventArea3Name) ? "Cultural & Networking Arena" : ev.EventArea3Name.Trim());
            cmd.Parameters.AddWithValue("$fc1", string.IsNullOrWhiteSpace(ev.FoodCounter1Name) ? "North Refreshment & Water Court" : ev.FoodCounter1Name.Trim());
            cmd.Parameters.AddWithValue("$fc2", string.IsNullOrWhiteSpace(ev.FoodCounter2Name) ? "Central Dining & Beverage Plaza" : ev.FoodCounter2Name.Trim());
            cmd.Parameters.AddWithValue("$fc3", string.IsNullOrWhiteSpace(ev.FoodCounter3Name) ? "South Food & Rest Court" : ev.FoodCounter3Name.Trim());
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return ev with { EventId = eventId, UpdatedAtUtc = now };
    }

    public async Task<bool> ActivateEventAsync(string eventId, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        await using (var clearCmd = conn.CreateCommand())
        {
            clearCmd.Transaction = tx;
            clearCmd.CommandText = "UPDATE event_masters SET is_active = 0;";
            await clearCmd.ExecuteNonQueryAsync(ct);
        }

        int rows;
        await using (var actCmd = conn.CreateCommand())
        {
            actCmd.Transaction = tx;
            actCmd.CommandText = "UPDATE event_masters SET is_active = 1, updated_at_utc = $now WHERE event_id = $id;";
            actCmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            actCmd.Parameters.AddWithValue("$id", eventId.Trim().ToUpperInvariant());
            rows = await actCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return rows > 0;
    }

    public async Task<(bool Success, string? Error)> DeleteEventAsync(string eventId, CancellationToken ct = default)
    {
        var id = eventId.Trim().ToUpperInvariant();
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);

        await using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = "SELECT is_active FROM event_masters WHERE event_id = $id LIMIT 1;";
            checkCmd.Parameters.AddWithValue("$id", id);
            var scalar = await checkCmd.ExecuteScalarAsync(ct);
            if (scalar is null || scalar == DBNull.Value)
            {
                return (false, "Event not found.");
            }
            if (Convert.ToInt32(scalar) == 1)
            {
                return (false, "Cannot delete the currently Active event. Activate another event first.");
            }
        }

        await using var delCmd = conn.CreateCommand();
        delCmd.CommandText = "DELETE FROM event_masters WHERE event_id = $id;";
        delCmd.Parameters.AddWithValue("$id", id);
        await delCmd.ExecuteNonQueryAsync(ct);
        return (true, null);
    }

    private static EventMaster ReadEvent(SqliteDataReader r) =>
        new(
            r.GetString(0),
            r.GetString(1),
            r.GetString(2),
            r.GetString(3),
            r.GetString(4),
            r.GetString(5),
            r.GetString(6),
            r.GetString(7),
            r.GetString(8),
            r.GetString(9),
            r.IsDBNull(10) ? null : r.GetString(10),
            r.GetInt32(11) == 1,
            DateTimeOffset.Parse(r.GetString(12)),
            r.IsDBNull(13) ? "Main Stage & Keynote Arena" : r.GetString(13),
            r.IsDBNull(14) ? "Tech Pods & Innovation Hub" : r.GetString(14),
            r.IsDBNull(15) ? "Cultural & Networking Arena" : r.GetString(15),
            r.IsDBNull(16) ? "North Refreshment & Water Court" : r.GetString(16),
            r.IsDBNull(17) ? "Central Dining & Beverage Plaza" : r.GetString(17),
            r.IsDBNull(18) ? "South Food & Rest Court" : r.GetString(18));

    public async Task<IReadOnlyList<object>> GetActiveWristbandsWithLocationAsync(string? zoneId = null, int limit = 100, CancellationToken ct = default)
    {
        var results = new List<object>();
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT w.tid, w.status, w.active_booking_id, w.counter_id, w.last_issued_at_utc,
                   b.group_id, b.visitor_category, b.slot_id,
                   lm.zone_id, z.name, lm.gate_id, lm.direction, lm.event_time_utc
            FROM wristbands w
            LEFT JOIN bookings b ON b.booking_id = w.active_booking_id
            LEFT JOIN (
                SELECT m1.tid, m1.zone_id, m1.gate_id, m1.direction, m1.event_time_utc
                FROM movement_events m1
                INNER JOIN (
                    SELECT tid, MAX(event_time_utc) AS max_t
                    FROM movement_events
                    GROUP BY tid
                ) m2 ON m1.tid = m2.tid AND m1.event_time_utc = m2.max_t
            ) lm ON lm.tid = w.tid
            LEFT JOIN venue_zones z ON z.zone_id = lm.zone_id
            WHERE w.status = 'Active'
              AND ($zoneFilter IS NULL OR lm.zone_id = $zoneFilter)
            ORDER BY COALESCE(lm.event_time_utc, w.last_issued_at_utc) DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$zoneFilter", string.IsNullOrWhiteSpace(zoneId) ? (object)DBNull.Value : zoneId.Trim());
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 300));

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            results.Add(new
            {
                tid = r.GetString(0),
                status = r.GetString(1),
                bookingId = r.IsDBNull(2) ? null : r.GetString(2),
                counterId = r.IsDBNull(3) ? null : r.GetString(3),
                issuedAtUtc = r.IsDBNull(4) ? null : r.GetString(4),
                groupId = r.IsDBNull(5) ? null : r.GetString(5),
                visitorCategory = r.IsDBNull(6) ? null : r.GetString(6),
                slotId = r.IsDBNull(7) ? null : r.GetString(7),
                currentZoneId = r.IsDBNull(8) ? "Z-ENTRY" : r.GetString(8),
                currentZoneName = r.IsDBNull(9) ? "Entry / Counter Area" : r.GetString(9),
                lastGateId = r.IsDBNull(10) ? "COUNTER" : r.GetString(10),
                lastDirection = r.IsDBNull(11) ? "In" : r.GetString(11),
                lastSeenUtc = r.IsDBNull(12) ? (r.IsDBNull(4) ? null : r.GetString(4)) : r.GetString(12)
            });
        }
        return results;
    }

    public async Task<IReadOnlyList<object>> GetMovementHistoryAsync(string tid, int limit = 50, CancellationToken ct = default)
    {
        var trail = new List<object>();
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT m.event_id, m.event_time_utc, m.zone_id, COALESCE(z.name, m.zone_id),
                   m.gate_id, COALESCE(g.name, m.gate_id), m.direction, m.slot_id, m.source
            FROM movement_events m
            LEFT JOIN venue_zones z ON z.zone_id = m.zone_id
            LEFT JOIN rfid_gates g ON g.gate_id = m.gate_id
            WHERE m.tid = $tid
            ORDER BY m.event_time_utc DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$tid", tid.Trim());
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 200));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            trail.Add(new
            {
                eventId = r.GetString(0),
                eventTimeUtc = r.GetString(1),
                zoneId = r.GetString(2),
                zoneName = r.GetString(3),
                gateId = r.GetString(4),
                gateName = r.GetString(5),
                direction = r.GetString(6),
                slotId = r.GetString(7),
                source = r.GetString(8)
            });
        }
        return trail;
    }

    public async Task<IReadOnlyList<object>> SearchVisitorsAsync(string query, string actor, CancellationToken ct = default)
    {
        var q = query.Trim();
        var matches = new List<object>();
        if (string.IsNullOrWhiteSpace(q))
        {
            return matches;
        }

        // Write DPDP audit entry for Command & Control search
        await using (var piiConn = new SqliteConnection(_db.PiiVaultConnectionString))
        {
            await piiConn.OpenAsync(ct);
            await AesGcmPiiVaultService.WriteAuditAsync(
                piiConn, actor, "COMMAND_SEARCH_VISITOR", "SearchQuery", q, "CrowdSafetyAndTracking", "EXECUTED", ct);
        }

        // Load recent bookings & join authorized PII metadata in-memory for flexible Name/Phone/Group/Booking/TID search
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT b.booking_id, b.person_token_id, b.visitor_category, b.group_id, b.slot_id, b.status,
                   w.tid, w.status
            FROM bookings b
            LEFT JOIN wristbands w ON w.active_booking_id = b.booking_id
            ORDER BY b.created_at_utc DESC
            LIMIT 250;
            """;

        var candidates = new List<(string BookingId, string PersonTokenId, string Cat, string? GroupId, string SlotId, string BookingStatus, string? Tid, string? WbStatus)>();
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                candidates.Add((
                    r.GetString(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.GetString(4),
                    r.GetString(5),
                    r.IsDBNull(6) ? null : r.GetString(6),
                    r.IsDBNull(7) ? null : r.GetString(7)));
            }
        }

        foreach (var c in candidates)
        {
            var pii = await _piiVault.ResolveForAuthorizedPurposeAsync(c.PersonTokenId, actor, "CommandCenterSearch", ct);
            var hit = c.BookingId.Contains(q, StringComparison.OrdinalIgnoreCase)
                      || c.PersonTokenId.Contains(q, StringComparison.OrdinalIgnoreCase)
                      || (!string.IsNullOrEmpty(c.GroupId) && c.GroupId.Contains(q, StringComparison.OrdinalIgnoreCase))
                      || (!string.IsNullOrEmpty(c.Tid) && c.Tid.Contains(q, StringComparison.OrdinalIgnoreCase))
                      || (pii is not null && (
                          pii.FullName.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || pii.PhoneNumber.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || pii.EmergencyContactPhone.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || (!string.IsNullOrEmpty(pii.GroupName) && pii.GroupName.Contains(q, StringComparison.OrdinalIgnoreCase))));

            if (!hit)
            {
                continue;
            }

            var history = !string.IsNullOrWhiteSpace(c.Tid)
                ? await GetMovementHistoryAsync(c.Tid, 20, ct)
                : [];

            matches.Add(new
            {
                bookingId = c.BookingId,
                personTokenId = c.PersonTokenId,
                visitorCategory = c.Cat,
                groupId = c.GroupId ?? pii?.GroupId,
                groupName = pii?.GroupName,
                slotId = c.SlotId,
                bookingStatus = c.BookingStatus,
                tid = c.Tid,
                wristbandStatus = c.WbStatus,
                fullName = pii?.FullName ?? "[Purged / Anonymous]",
                gender = pii?.Gender ?? "—",
                bloodGroup = pii?.BloodGroup ?? "Unknown",
                medicalHistory = pii?.MedicalHistory ?? "None reported",
                phone = pii?.PhoneNumber ?? "—",
                emergencyContact = pii is null ? "—" : $"{pii.EmergencyContactName} ({pii.EmergencyContactPhone})",
                maskedIdentifier = pii?.MaskedIdentifier ?? "PURGED",
                lastSeen = history.FirstOrDefault(),
                movementHistory = history
            });

            if (matches.Count >= 25)
            {
                break;
            }
        }

        return matches;
    }

    public async Task<object> GetVisitorFullHistoryAsync(
        string personTokenId,
        PiiPayload payload,
        DateTimeOffset registeredAtUtc,
        IQrTokenService qrService,
        ISecuritiComplianceService compliance,
        CancellationToken ct = default)
    {
        var timeline = new List<(DateTimeOffset Timestamp, string ActivityType, string Title, string Detail)>();
        timeline.Add((registeredAtUtc, "REGISTRATION", "Registered & ID Verified",
            $"{payload.FullName} ({payload.MaskedIdentifier}) verified via {payload.VerificationRef}. Group: {payload.GroupId ?? "Individual"}"));

        var consent = await compliance.GetConsentAsync(personTokenId, ct);
        if (consent is not null)
        {
            timeline.Add((consent.ConsentedAtUtc, "DPDP_CONSENT", "DPDP Act 2023 Consent Recorded",
                $"Consent Receipt {consent.ReceiptId} ({consent.NoticeVersion}, {consent.Language.ToUpperInvariant()})"));
            if (consent.IsWithdrawn && consent.WithdrawnAtUtc.HasValue)
            {
                timeline.Add((consent.WithdrawnAtUtc.Value, "DPDP_WITHDRAW", "Consent Withdrawn", "Privacy consent withdrawn."));
            }
        }

        var bookings = new List<object>();
        var bindings = new List<object>();

        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);

        await using (var bCmd = conn.CreateCommand())
        {
            bCmd.CommandText = """
                SELECT booking_id, person_token_id, visitor_category, group_id, slot_id, visit_date, gate_code,
                       qr_jti, signed_qr_token, status, created_at_utc, issued_at_utc
                FROM bookings
                WHERE person_token_id = $pid
                ORDER BY created_at_utc DESC;
                """;
            bCmd.Parameters.AddWithValue("$pid", personTokenId);
            await using var br = await bCmd.ExecuteReaderAsync(ct);
            var bkRecords = new List<BookingRecord>();
            while (await br.ReadAsync(ct))
            {
                bkRecords.Add(SlotBookingService.ReadBooking(br));
            }

            foreach (var b in bkRecords)
            {
                bookings.Add(new
                {
                    b.BookingId,
                    b.SlotId,
                    visitDate = b.VisitDate.ToString("yyyy-MM-dd"),
                    b.GateCode,
                    status = b.Status.ToString(),
                    b.SignedQrToken,
                    qrSvg = qrService.RenderQrSvg(b.SignedQrToken)
                });

                timeline.Add((b.CreatedAtUtc, "SLOT_BOOKING", $"Slot Booked ({b.BookingId})",
                    $"Date {b.VisitDate:yyyy-MM-dd} • Slot {b.SlotId} • Entry Gate {b.GateCode} • QR Generated"));

                // Fetch RFID bindings for this booking
                await using var wbCmd = conn.CreateCommand();
                wbCmd.CommandText = """
                    SELECT wb.tid, wb.counter_id, wb.issued_at_utc, wb.released_at_utc, w.status, w.waterproof_rating
                    FROM wristband_bindings wb
                    LEFT JOIN wristbands w ON w.tid = wb.tid
                    WHERE wb.booking_id = $bid
                    ORDER BY wb.issued_at_utc ASC;
                    """;
                wbCmd.Parameters.AddWithValue("$bid", b.BookingId);
                await using var wr = await wbCmd.ExecuteReaderAsync(ct);
                while (await wr.ReadAsync(ct))
                {
                    var tid = wr.GetString(0);
                    var counter = wr.GetString(1);
                    var issuedAt = DateTimeOffset.Parse(wr.GetString(2));
                    DateTimeOffset? releasedAt = wr.IsDBNull(3) ? null : DateTimeOffset.Parse(wr.GetString(3));
                    var wbStatus = wr.IsDBNull(4) ? "Unknown" : wr.GetString(4);
                    var wpRating = wr.IsDBNull(5) ? "IP68-Waterproof" : wr.GetString(5);

                    bindings.Add(new
                    {
                        tid,
                        bookingId = b.BookingId,
                        counterId = counter,
                        issuedAtUtc = issuedAt,
                        releasedAtUtc = releasedAt,
                        currentStatus = wbStatus,
                        waterproofRating = wpRating
                    });

                    timeline.Add((issuedAt, "RFID_ISSUED", $"Waterproof RFID Wristband Issued ({tid})",
                        $"Issued at {counter} ({wpRating}) for Booking {b.BookingId}"));

                    if (releasedAt.HasValue)
                    {
                        timeline.Add((releasedAt.Value, "RFID_RETURNED", $"Wristband Returned ({tid})",
                            $"Returned at exit collection for sanitization & reuse."));
                    }

                    // Fetch all gate movement events for this TID during the binding window
                    await using var mCmd = conn.CreateCommand();
                    mCmd.CommandText = """
                        SELECT m.event_time_utc, COALESCE(z.name, m.zone_id), COALESCE(g.name, m.gate_id), m.direction
                        FROM movement_events m
                        LEFT JOIN venue_zones z ON z.zone_id = m.zone_id
                        LEFT JOIN rfid_gates g ON g.gate_id = m.gate_id
                        WHERE m.tid = $tid AND m.event_time_utc >= $start AND ($end IS NULL OR m.event_time_utc <= $end)
                        ORDER BY m.event_time_utc ASC;
                        """;
                    mCmd.Parameters.AddWithValue("$tid", tid);
                    mCmd.Parameters.AddWithValue("$start", issuedAt.AddSeconds(-5).ToString("O"));
                    mCmd.Parameters.AddWithValue("$end", releasedAt?.AddSeconds(5).ToString("O") ?? (object)DBNull.Value);
                    await using var mr = await mCmd.ExecuteReaderAsync(ct);
                    while (await mr.ReadAsync(ct))
                    {
                        var evTime = DateTimeOffset.Parse(mr.GetString(0));
                        var zName = mr.GetString(1);
                        var gName = mr.GetString(2);
                        var dir = mr.GetString(3);
                        timeline.Add((evTime, "GATE_MOVEMENT", $"Visited {zName} ({dir})",
                            $"Scanned at {gName} wearing wristband {tid}"));
                    }
                }
            }
        }

        var orderedTimeline = timeline
            .OrderByDescending(t => t.Timestamp)
            .Select(t => new
            {
                timestampUtc = t.Timestamp,
                activityType = t.ActivityType,
                title = t.Title,
                detail = t.Detail
            })
            .ToList();

        return new
        {
            personTokenId,
            visitor = new
            {
                payload.FullName,
                payload.Gender,
                payload.MaskedIdentifier,
                payload.CountryCode,
                payload.PhoneNumber,
                payload.Email,
                payload.EmergencyContactName,
                payload.EmergencyContactPhone,
                bloodGroup = payload.BloodGroup ?? "Unknown",
                medicalHistory = payload.MedicalHistory ?? "None reported",
                payload.GroupId,
                payload.GroupName,
                registeredAtUtc
            },
            consentReceipt = consent,
            bookings,
            wristbands = bindings,
            timeline = orderedTimeline
        };
    }
}
