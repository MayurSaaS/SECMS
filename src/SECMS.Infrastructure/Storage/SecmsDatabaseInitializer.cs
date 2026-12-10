using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using SECMS.Domain;

namespace SECMS.Infrastructure.Storage;

public sealed class SecmsDatabaseInitializer
{
    private readonly SecmsOptions _options;

    public SecmsDatabaseInitializer(IOptions<SecmsOptions> options)
    {
        _options = options.Value;
    }

    public string PiiVaultConnectionString => $"Data Source={_options.PiiVaultDbPath};Cache=Shared";
    public string CoreAnalyticsConnectionString => $"Data Source={_options.CoreAnalyticsDbPath};Cache=Shared";

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        EnsureParentDirectory(_options.PiiVaultDbPath);
        EnsureParentDirectory(_options.CoreAnalyticsDbPath);

        await InitializePiiVaultAsync(ct);
        await InitializeCoreAnalyticsAsync(ct);
        await SeedInitialDataAsync(ct);
        await SeedDefaultEventMasterAsync(ct);
        await SeedDefaultStaffUsersAsync(ct);
    }

    private async Task SeedDefaultEventMasterAsync(CancellationToken ct)
    {
        await using var conn = new SqliteConnection(CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);

        await using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = "SELECT COUNT(1) FROM event_masters;";
        if (Convert.ToInt64(await checkCmd.ExecuteScalarAsync(ct)) > 0)
        {
            return;
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO event_masters (
                event_id, title, description, event_dates, venue_name, venue_address,
                venue_size, venue_highlights, expected_footfall, floor_plan_notes,
                floor_plan_image_url, is_active, updated_at_utc)
            VALUES (
                'EVT-2026-MAIN',
                'SMART EVENT & CROWD SUMMIT 2026',
                'Bringing together citizens, NRI delegates, authorities, and smart-city exhibitors under one roof with seamless UID/Passport verification, time-slot entry, and IP68 waterproof reusable RFID wristbands.',
                '20-22 Dec 2026',
                'GUCEC, Ahmedabad',
                'Gujarat University Convention & Exhibition Centre, Ahmedabad',
                '15,000+ Sq. Meter (60 Acres)',
                'A 60-acre premier hub in the heart of Ahmedabad, GUCEC features massive column-less halls, holding plazas, food courts, and dedicated medical & RFID issuance wings built for massive crowd throughput.',
                '1–1.5 Crore Wristbands / Day Architecture',
                'Includes Main Entry Plaza (Z-ENTRY), Security Holding Lounge (Z-HOLDING), Main Convention Hall (Z-SANCTUM), Heritage & Tech Pavilion (Z-EXPO), Medical Wing (Z-MEDICAL), and Exit Collection Gates (Z-EXIT).',
                NULL,
                1,
                $now);
            """;
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task SeedDefaultStaffUsersAsync(CancellationToken ct)
    {
        await using var conn = new SqliteConnection(PiiVaultConnectionString);
        await conn.OpenAsync(ct);

        await using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = "SELECT COUNT(1) FROM staff_users;";
        if (Convert.ToInt64(await checkCmd.ExecuteScalarAsync(ct)) > 0)
        {
            return;
        }

        var defaults = new[]
        {
            ("admin", "System Administrator & DPO", StaffRole.AdminDpo, "Admin@2026"),
            ("counter01", "Authorised Counter Operator 01", StaffRole.CounterOperator, "Counter@2026"),
            ("command01", "Command & Control Officer 01", StaffRole.CommandCenter, "Command@2026")
        };

        var now = DateTimeOffset.UtcNow.ToString("O");
        foreach (var (loginId, fullName, role, password) in defaults)
        {
            var saltBytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
            var hashBytes = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
                password,
                saltBytes,
                100_000,
                System.Security.Cryptography.HashAlgorithmName.SHA256,
                32);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO staff_users (login_id, full_name, role, password_salt, password_hash, is_active, created_at_utc)
                VALUES ($id, $name, $role, $salt, $hash, 1, $now);
                """;
            cmd.Parameters.AddWithValue("$id", loginId);
            cmd.Parameters.AddWithValue("$name", fullName);
            cmd.Parameters.AddWithValue("$role", role.ToString());
            cmd.Parameters.AddWithValue("$salt", Convert.ToBase64String(saltBytes));
            cmd.Parameters.AddWithValue("$hash", Convert.ToBase64String(hashBytes));
            cmd.Parameters.AddWithValue("$now", now);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static void EnsureParentDirectory(string dbPath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(dbPath));
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    private async Task InitializePiiVaultAsync(CancellationToken ct)
    {
        await using var conn = new SqliteConnection(PiiVaultConnectionString);
        await conn.OpenAsync(ct);

        var sql = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS pii_vault (
                person_token_id TEXT PRIMARY KEY,
                identity_type TEXT NOT NULL,
                visitor_category TEXT NOT NULL,
                id_hash TEXT NOT NULL,
                contact_hash TEXT NULL,
                masked_identifier TEXT NOT NULL,
                encrypted_payload TEXT NOT NULL,
                nonce TEXT NOT NULL,
                tag TEXT NOT NULL,
                created_at_utc TEXT NOT NULL,
                retention_expires_at_utc TEXT NOT NULL,
                is_purged INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS idx_pii_vault_id_hash ON pii_vault(id_hash);

            CREATE TABLE IF NOT EXISTS consent_receipts (
                receipt_id TEXT PRIMARY KEY,
                person_token_id TEXT NOT NULL,
                notice_version TEXT NOT NULL,
                language TEXT NOT NULL,
                granted_purposes_json TEXT NOT NULL,
                is_withdrawn INTEGER NOT NULL DEFAULT 0,
                consented_at_utc TEXT NOT NULL,
                withdrawn_at_utc TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS dsr_requests (
                dsr_id TEXT PRIMARY KEY,
                person_token_id TEXT NOT NULL,
                request_type TEXT NOT NULL,
                status TEXT NOT NULL,
                details TEXT NOT NULL,
                created_at_utc TEXT NOT NULL,
                resolved_at_utc TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS audit_logs (
                audit_id TEXT PRIMARY KEY,
                timestamp_utc TEXT NOT NULL,
                actor TEXT NOT NULL,
                action TEXT NOT NULL,
                resource_type TEXT NOT NULL,
                resource_id TEXT NOT NULL,
                purpose TEXT NOT NULL,
                outcome TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS staff_users (
                login_id TEXT PRIMARY KEY,
                full_name TEXT NOT NULL,
                role TEXT NOT NULL,
                password_salt TEXT NOT NULL,
                password_hash TEXT NOT NULL,
                is_active INTEGER NOT NULL DEFAULT 1,
                created_at_utc TEXT NOT NULL,
                last_login_utc TEXT NULL
            );
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);

        await EnsureColumnAsync(conn, "pii_vault", "contact_hash", "TEXT NULL", ct);
    }

    private async Task InitializeCoreAnalyticsAsync(CancellationToken ct)
    {
        await using var conn = new SqliteConnection(CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);

        var sql = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS time_slots (
                slot_id TEXT PRIMARY KEY,
                visit_date TEXT NOT NULL,
                window_label TEXT NOT NULL,
                gate_code TEXT NOT NULL,
                total_capacity INTEGER NOT NULL,
                reserved_count INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS bookings (
                booking_id TEXT PRIMARY KEY,
                person_token_id TEXT NOT NULL,
                visitor_category TEXT NOT NULL,
                group_id TEXT NULL,
                slot_id TEXT NOT NULL,
                visit_date TEXT NOT NULL,
                gate_code TEXT NOT NULL,
                qr_jti TEXT NOT NULL UNIQUE,
                signed_qr_token TEXT NOT NULL,
                status TEXT NOT NULL,
                created_at_utc TEXT NOT NULL,
                issued_at_utc TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_bookings_slot ON bookings(slot_id);
            CREATE INDEX IF NOT EXISTS idx_bookings_person_slot ON bookings(person_token_id, slot_id);

            CREATE TABLE IF NOT EXISTS wristbands (
                tid TEXT PRIMARY KEY,
                epc TEXT NOT NULL,
                batch_id TEXT NOT NULL,
                hardware_type TEXT NOT NULL,
                waterproof_rating TEXT NOT NULL,
                status TEXT NOT NULL,
                reuse_count INTEGER NOT NULL DEFAULT 0,
                active_booking_id TEXT NULL,
                counter_id TEXT NULL,
                last_issued_at_utc TEXT NULL,
                last_sanitized_at_utc TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS wristband_bindings (
                binding_id TEXT PRIMARY KEY,
                tid TEXT NOT NULL,
                booking_id TEXT NOT NULL,
                counter_id TEXT NOT NULL,
                issued_at_utc TEXT NOT NULL,
                released_at_utc TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS venue_zones (
                zone_id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                max_capacity INTEGER NOT NULL,
                warning_threshold_pct INTEGER NOT NULL,
                critical_threshold_pct INTEGER NOT NULL,
                entry_stopped INTEGER NOT NULL DEFAULT 0,
                entry_stop_reason TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS rfid_gates (
                gate_id TEXT PRIMARY KEY,
                zone_id TEXT NOT NULL,
                name TEXT NOT NULL,
                default_direction TEXT NOT NULL,
                reader_protocol TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS movement_events (
                event_id TEXT PRIMARY KEY,
                event_time_utc TEXT NOT NULL,
                zone_id TEXT NOT NULL,
                gate_id TEXT NOT NULL,
                direction TEXT NOT NULL,
                tid TEXT NOT NULL,
                slot_id TEXT NOT NULL,
                visitor_category TEXT NOT NULL,
                source TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_movement_tid_time ON movement_events(tid, event_time_utc DESC);
            CREATE INDEX IF NOT EXISTS idx_movement_zone_time ON movement_events(zone_id, event_time_utc);

            CREATE TABLE IF NOT EXISTS event_masters (
                event_id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                description TEXT NOT NULL,
                event_dates TEXT NOT NULL,
                venue_name TEXT NOT NULL,
                venue_address TEXT NOT NULL,
                venue_size TEXT NOT NULL,
                venue_highlights TEXT NOT NULL,
                expected_footfall TEXT NOT NULL,
                floor_plan_notes TEXT NOT NULL,
                floor_plan_image_url TEXT NULL,
                is_active INTEGER NOT NULL DEFAULT 0,
                updated_at_utc TEXT NOT NULL,
                event_area_1_name TEXT NOT NULL DEFAULT 'Main Stage & Keynote Arena',
                event_area_2_name TEXT NOT NULL DEFAULT 'Tech Pods & Innovation Hub',
                event_area_3_name TEXT NOT NULL DEFAULT 'Cultural & Networking Arena',
                food_counter_1_name TEXT NOT NULL DEFAULT 'North Refreshment & Water Court',
                food_counter_2_name TEXT NOT NULL DEFAULT 'Central Dining & Beverage Plaza',
                food_counter_3_name TEXT NOT NULL DEFAULT 'South Food & Rest Court'
            );
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);

        // Ensure new columns exist on already-initialized POC databases
        await EnsureColumnAsync(conn, "bookings", "group_id", "TEXT NULL", ct);
        await EnsureColumnAsync(conn, "venue_zones", "entry_stopped", "INTEGER NOT NULL DEFAULT 0", ct);
        await EnsureColumnAsync(conn, "venue_zones", "entry_stop_reason", "TEXT NULL", ct);
        await EnsureColumnAsync(conn, "event_masters", "event_area_1_name", "TEXT NOT NULL DEFAULT 'Main Stage & Keynote Arena'", ct);
        await EnsureColumnAsync(conn, "event_masters", "event_area_2_name", "TEXT NOT NULL DEFAULT 'Tech Pods & Innovation Hub'", ct);
        await EnsureColumnAsync(conn, "event_masters", "event_area_3_name", "TEXT NOT NULL DEFAULT 'Cultural & Networking Arena'", ct);
        await EnsureColumnAsync(conn, "event_masters", "food_counter_1_name", "TEXT NOT NULL DEFAULT 'North Refreshment & Water Court'", ct);
        await EnsureColumnAsync(conn, "event_masters", "food_counter_2_name", "TEXT NOT NULL DEFAULT 'Central Dining & Beverage Plaza'", ct);
        await EnsureColumnAsync(conn, "event_masters", "food_counter_3_name", "TEXT NOT NULL DEFAULT 'South Food & Rest Court'", ct);
    }

    private static async Task EnsureColumnAsync(SqliteConnection conn, string table, string col, string colDef, CancellationToken ct)
    {
        await using var pragma = conn.CreateCommand();
        pragma.CommandText = $"PRAGMA table_info({table});";
        await using var r = await pragma.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            if (string.Equals(r.GetString(1), col, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }
        await using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {col} {colDef};";
        await alter.ExecuteNonQueryAsync(ct);
    }

    private async Task SeedInitialDataAsync(CancellationToken ct)
    {
        await using var conn = new SqliteConnection(CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);

        await using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = "SELECT COUNT(1) FROM venue_zones;";
        var zoneCount = Convert.ToInt64(await checkCmd.ExecuteScalarAsync(ct));
        if (zoneCount > 0)
        {
            return;
        }

        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        var zones = new[]
        {
            ("Z-ENTRY", "Main Entry Plaza", 50000, 75, 90),
            ("Z-HOLDING", "Holding & Security Lounge", 35000, 75, 90),
            ("Z-SANCTUM", "Main Event / Sanctum Hall", 25000, 70, 88),
            ("Z-EXPO", "Exhibition & Heritage Pavilion", 30000, 75, 90),
            ("Z-MEDICAL", "Medical & Assistance Wing", 5000, 70, 85),
            ("Z-EXIT", "Exit & Wristband Collection", 40000, 80, 92)
        };

        foreach (var (id, name, cap, warn, crit) in zones)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO venue_zones (zone_id, name, max_capacity, warning_threshold_pct, critical_threshold_pct)
                VALUES ($id, $name, $cap, $warn, $crit);
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$name", name);
            cmd.Parameters.AddWithValue("$cap", cap);
            cmd.Parameters.AddWithValue("$warn", warn);
            cmd.Parameters.AddWithValue("$crit", crit);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var gates = new[]
        {
            ("G-ENTRY-01", "Z-ENTRY", "North Entry UHF Portal", "In", "LLRP-UHF-Gen2"),
            ("G-HOLD-01", "Z-HOLDING", "Holding Area Entry Portal", "In", "LLRP-UHF-Gen2"),
            ("G-HOLD-OUT", "Z-HOLDING", "Holding Area Exit Portal", "Out", "LLRP-UHF-Gen2"),
            ("G-SANCTUM-IN", "Z-SANCTUM", "Main Hall North Portal", "In", "LLRP-UHF-Gen2"),
            ("G-SANCTUM-OUT", "Z-SANCTUM", "Main Hall South Portal", "Out", "LLRP-UHF-Gen2"),
            ("G-EXPO-IN", "Z-EXPO", "Pavilion Entry Portal", "In", "LLRP-UHF-Gen2"),
            ("G-EXPO-OUT", "Z-EXPO", "Pavilion Exit Portal", "Out", "LLRP-UHF-Gen2"),
            ("G-MED-IN", "Z-MEDICAL", "Medical Desk NFC/UHF Gate", "In", "NFC-UHF-Dual"),
            ("G-EXIT-01", "Z-EXIT", "Main Exit Collection Drop", "Out", "LLRP-UHF-Gen2")
        };

        foreach (var (gid, zid, gname, dir, proto) in gates)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO rfid_gates (gate_id, zone_id, name, default_direction, reader_protocol)
                VALUES ($gid, $zid, $gname, $dir, $proto);
                """;
            cmd.Parameters.AddWithValue("$gid", gid);
            cmd.Parameters.AddWithValue("$zid", zid);
            cmd.Parameters.AddWithValue("$gname", gname);
            cmd.Parameters.AddWithValue("$dir", dir);
            cmd.Parameters.AddWithValue("$proto", proto);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var windows = new[]
        {
            ("S1", "06:00 - 09:00", "GATE-A", 250000),
            ("S2", "09:00 - 12:00", "GATE-A", 350000),
            ("S3", "12:00 - 15:00", "GATE-B", 300000),
            ("S4", "15:00 - 18:00", "GATE-B", 350000),
            ("S5", "18:00 - 21:00", "GATE-C", 250000)
        };

        for (var d = 0; d < 7; d++)
        {
            var date = today.AddDays(d);
            foreach (var (code, label, gate, cap) in windows)
            {
                var slotId = $"{date:yyyyMMdd}-{code}";
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO time_slots (slot_id, visit_date, window_label, gate_code, total_capacity, reserved_count)
                    VALUES ($id, $date, $label, $gate, $cap, 0);
                    """;
                cmd.Parameters.AddWithValue("$id", slotId);
                cmd.Parameters.AddWithValue("$date", date.ToString("yyyy-MM-dd"));
                cmd.Parameters.AddWithValue("$label", label);
                cmd.Parameters.AddWithValue("$gate", gate);
                cmd.Parameters.AddWithValue("$cap", cap);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        // Seed 120 waterproof reusable Dual-Frequency UHF+NFC wristbands in stock
        var sanitizedTime = DateTimeOffset.UtcNow.AddHours(-6).ToString("O");
        for (var i = 1; i <= 120; i++)
        {
            var tid = $"E280117020000000{i:D4}";
            var epc = $"3034257BF7194E40{i:D8}";
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO wristbands (tid, epc, batch_id, hardware_type, waterproof_rating, status, reuse_count, last_sanitized_at_utc)
                VALUES ($tid, $epc, 'BATCH-2026-W01', 'UHF-Gen2v2+NFC-Dual', 'IP68-Waterproof', 'InStock', 0, $sanitized);
                """;
            cmd.Parameters.AddWithValue("$tid", tid);
            cmd.Parameters.AddWithValue("$epc", epc);
            cmd.Parameters.AddWithValue("$sanitized", sanitizedTime);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }
}
