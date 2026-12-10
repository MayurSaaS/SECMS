using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using SECMS.Domain;
using SECMS.Infrastructure.Storage;

namespace SECMS.Infrastructure.Security;

public sealed class StaffAuthService
{
    private readonly SecmsDatabaseInitializer _db;

    public StaffAuthService(SecmsDatabaseInitializer db)
    {
        _db = db;
    }

    public async Task<(bool Success, StaffUser? User, string? Error)> AuthenticateAsync(
        string loginId,
        string password,
        CancellationToken ct = default)
    {
        var normalizedId = (loginId ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalizedId) || string.IsNullOrEmpty(password))
        {
            return (false, null, "Login ID and Password are required.");
        }

        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);

        string? fullName = null;
        string? roleStr = null;
        string? saltB64 = null;
        string? hashB64 = null;
        var isActive = false;
        DateTimeOffset createdAt = default;

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT full_name, role, password_salt, password_hash, is_active, created_at_utc
                FROM staff_users
                WHERE login_id = $id
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$id", normalizedId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                await AesGcmPiiVaultService.WriteAuditAsync(
                    conn, normalizedId, "STAFF_LOGIN", "StaffUser", normalizedId, "PortalAuthentication", "FAILED_UNKNOWN_USER", ct);
                return (false, null, "Invalid Login ID or Password.");
            }

            fullName = r.GetString(0);
            roleStr = r.GetString(1);
            saltB64 = r.GetString(2);
            hashB64 = r.GetString(3);
            isActive = r.GetInt32(4) == 1;
            createdAt = DateTimeOffset.Parse(r.GetString(5));
        }

        if (!isActive)
        {
            await AesGcmPiiVaultService.WriteAuditAsync(
                conn, normalizedId, "STAFF_LOGIN", "StaffUser", normalizedId, "PortalAuthentication", "DENIED_DISABLED", ct);
            return (false, null, "This account is disabled. Contact System Administrator.");
        }

        var salt = Convert.FromBase64String(saltB64!);
        var expectedHash = Convert.FromBase64String(hashB64!);
        var actualHash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);

        if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
        {
            await AesGcmPiiVaultService.WriteAuditAsync(
                conn, normalizedId, "STAFF_LOGIN", "StaffUser", normalizedId, "PortalAuthentication", "FAILED_BAD_PASSWORD", ct);
            return (false, null, "Invalid Login ID or Password.");
        }

        var now = DateTimeOffset.UtcNow;
        await using (var upd = conn.CreateCommand())
        {
            upd.CommandText = "UPDATE staff_users SET last_login_utc = $now WHERE login_id = $id;";
            upd.Parameters.AddWithValue("$now", now.ToString("O"));
            upd.Parameters.AddWithValue("$id", normalizedId);
            await upd.ExecuteNonQueryAsync(ct);
        }

        await AesGcmPiiVaultService.WriteAuditAsync(
            conn, normalizedId, "STAFF_LOGIN", "StaffUser", normalizedId, "PortalAuthentication", "SUCCESS", ct);

        return (true, new StaffUser(normalizedId, fullName!, Enum.Parse<StaffRole>(roleStr!), true, createdAt, now), null);
    }

    public async Task<IReadOnlyList<StaffUser>> ListUsersAsync(CancellationToken ct = default)
    {
        var list = new List<StaffUser>();
        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT login_id, full_name, role, is_active, created_at_utc, last_login_utc
            FROM staff_users
            ORDER BY role, login_id;
            """;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new StaffUser(
                r.GetString(0),
                r.GetString(1),
                Enum.Parse<StaffRole>(r.GetString(2)),
                r.GetInt32(3) == 1,
                DateTimeOffset.Parse(r.GetString(4)),
                r.IsDBNull(5) ? null : DateTimeOffset.Parse(r.GetString(5))));
        }

        return list;
    }

    public async Task<(bool Success, StaffUser? User, string? Error)> CreateUserAsync(
        string loginId,
        string fullName,
        StaffRole role,
        string? password,
        string actor,
        CancellationToken ct = default)
    {
        var id = (loginId ?? string.Empty).Trim().ToLowerInvariant();
        if (id.Length < 3 || string.IsNullOrWhiteSpace(fullName))
        {
            return (false, null, "Login ID (>=3 chars) and Full Name are required.");
        }

        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);

        await using var existCmd = conn.CreateCommand();
        existCmd.CommandText = "SELECT COUNT(1) FROM staff_users WHERE login_id = $id;";
        existCmd.Parameters.AddWithValue("$id", id);
        var exists = Convert.ToInt64(await existCmd.ExecuteScalarAsync(ct)) > 0;

        if (!exists && (string.IsNullOrWhiteSpace(password) || password.Length < 6))
        {
            return (false, null, "Password (>=6 chars) is required for a new user.");
        }
        if (!string.IsNullOrEmpty(password) && password.Length < 6)
        {
            return (false, null, "Password must be at least 6 characters.");
        }

        var now = DateTimeOffset.UtcNow;
        if (exists && string.IsNullOrEmpty(password))
        {
            await using var updCmd = conn.CreateCommand();
            updCmd.CommandText = "UPDATE staff_users SET full_name = $name, role = $role WHERE login_id = $id;";
            updCmd.Parameters.AddWithValue("$id", id);
            updCmd.Parameters.AddWithValue("$name", fullName.Trim());
            updCmd.Parameters.AddWithValue("$role", role.ToString());
            await updCmd.ExecuteNonQueryAsync(ct);
        }
        else
        {
            var salt = RandomNumberGenerator.GetBytes(16);
            var hash = Rfc2898DeriveBytes.Pbkdf2(password!, salt, 100_000, HashAlgorithmName.SHA256, 32);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO staff_users (login_id, full_name, role, password_salt, password_hash, is_active, created_at_utc)
                VALUES ($id, $name, $role, $salt, $hash, 1, $now)
                ON CONFLICT(login_id) DO UPDATE SET
                    full_name = excluded.full_name,
                    role = excluded.role,
                    password_salt = excluded.password_salt,
                    password_hash = excluded.password_hash,
                    is_active = 1;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$name", fullName.Trim());
            cmd.Parameters.AddWithValue("$role", role.ToString());
            cmd.Parameters.AddWithValue("$salt", Convert.ToBase64String(salt));
            cmd.Parameters.AddWithValue("$hash", Convert.ToBase64String(hash));
            cmd.Parameters.AddWithValue("$now", now.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await AesGcmPiiVaultService.WriteAuditAsync(
            conn, actor, "UPSERT_STAFF_USER", "StaffUser", id, "UserAdministration", $"ROLE_{role}", ct);

        return (true, new StaffUser(id, fullName.Trim(), role, true, now, null), null);
    }

    public async Task<bool> SetUserActiveAsync(string loginId, bool isActive, string actor, CancellationToken ct = default)
    {
        var id = (loginId ?? string.Empty).Trim().ToLowerInvariant();
        if (id == "admin" && !isActive)
        {
            return false; // Prevent locking out primary admin
        }

        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE staff_users SET is_active = $active WHERE login_id = $id;";
        cmd.Parameters.AddWithValue("$active", isActive ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", id);
        var rows = await cmd.ExecuteNonQueryAsync(ct);

        await AesGcmPiiVaultService.WriteAuditAsync(
            conn, actor, isActive ? "ENABLE_STAFF_USER" : "DISABLE_STAFF_USER", "StaffUser", id, "UserAdministration", rows > 0 ? "SUCCESS" : "NOT_FOUND", ct);

        return rows > 0;
    }

    public async Task<(bool Success, string? Error)> DeleteUserAsync(string loginId, string actor, CancellationToken ct = default)
    {
        var id = (loginId ?? string.Empty).Trim().ToLowerInvariant();
        if (id == "admin")
        {
            return (false, "Default administrator account cannot be deleted.");
        }

        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM staff_users WHERE login_id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        var rows = await cmd.ExecuteNonQueryAsync(ct);

        await AesGcmPiiVaultService.WriteAuditAsync(
            conn, actor, "DELETE_STAFF_USER", "StaffUser", id, "UserAdministration", rows > 0 ? "SUCCESS" : "NOT_FOUND", ct);

        return rows > 0 ? (true, null) : (false, "Staff user not found.");
    }
}
