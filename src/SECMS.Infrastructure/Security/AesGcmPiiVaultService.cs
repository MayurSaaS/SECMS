using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using SECMS.Domain;
using SECMS.Infrastructure.Storage;

namespace SECMS.Infrastructure.Security;

public sealed class AesGcmPiiVaultService : IPiiVaultService
{
    private readonly SecmsDatabaseInitializer _db;
    private readonly byte[] _aesKey;
    private readonly string _pepper;

    public AesGcmPiiVaultService(SecmsDatabaseInitializer db, IOptions<SecmsOptions> options)
    {
        _db = db;
        _pepper = options.Value.IdHashPepper;
        // Derive a deterministic 32-byte AES-256 key from configured secret
        _aesKey = SHA256.HashData(Encoding.UTF8.GetBytes(options.Value.MasterAesKeyBase64));
    }

    public async Task<PiiVaultRecord> StoreIdentityAsync(
        IdentityVerificationResult verified,
        PiiPayload payload,
        int retentionDays,
        CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);

        // Reuse active non-purged token for same id_hash to prevent duplicate Aadhaar/Passport identity bloat
        await using (var findCmd = conn.CreateCommand())
        {
            findCmd.CommandText = """
                SELECT person_token_id, identity_type, visitor_category, id_hash, masked_identifier,
                       encrypted_payload, nonce, tag, created_at_utc, retention_expires_at_utc, is_purged
                FROM pii_vault
                WHERE id_hash = $hash AND is_purged = 0
                LIMIT 1;
                """;
            findCmd.Parameters.AddWithValue("$hash", verified.SaltedHash);
            await using var reader = await findCmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                var existing = ReadVaultRecord(reader);
                await WriteAuditAsync(conn, "SYSTEM_REG", "REUSE_VAULT_TOKEN", "PiiVault", existing.PersonTokenId, "BookingRegistration", "SUCCESS", ct);
                return existing;
            }
        }

        var tokenId = $"PT-{Guid.NewGuid():N}"[..18].ToUpperInvariant();
        var now = DateTimeOffset.UtcNow;
        var expires = now.AddDays(Math.Max(1, retentionDays));
        var (cipher, nonce, tag) = EncryptPayload(payload);
        var contactHash = ComputeContactHash(payload.PhoneNumber, payload.Email);

        var record = new PiiVaultRecord(
            tokenId,
            verified.IdentityType,
            verified.VisitorCategory,
            verified.SaltedHash,
            verified.MaskedIdentifier,
            cipher,
            nonce,
            tag,
            now,
            expires,
            false);

        await using (var insertCmd = conn.CreateCommand())
        {
            insertCmd.CommandText = """
                INSERT INTO pii_vault (
                    person_token_id, identity_type, visitor_category, id_hash, contact_hash, masked_identifier,
                    encrypted_payload, nonce, tag, created_at_utc, retention_expires_at_utc, is_purged)
                VALUES ($tid, $itype, $vcat, $hash, $chash, $masked, $enc, $nonce, $tag, $created, $exp, 0);
                """;
            insertCmd.Parameters.AddWithValue("$tid", record.PersonTokenId);
            insertCmd.Parameters.AddWithValue("$itype", record.IdentityType.ToString());
            insertCmd.Parameters.AddWithValue("$vcat", record.VisitorCategory.ToString());
            insertCmd.Parameters.AddWithValue("$hash", record.IdHash);
            insertCmd.Parameters.AddWithValue("$chash", contactHash ?? (object)DBNull.Value);
            insertCmd.Parameters.AddWithValue("$masked", record.MaskedIdentifier);
            insertCmd.Parameters.AddWithValue("$enc", record.EncryptedPayloadBase64);
            insertCmd.Parameters.AddWithValue("$nonce", record.NonceBase64);
            insertCmd.Parameters.AddWithValue("$tag", record.TagBase64);
            insertCmd.Parameters.AddWithValue("$created", record.CreatedAtUtc.ToString("O"));
            insertCmd.Parameters.AddWithValue("$exp", record.RetentionExpiresAtUtc.ToString("O"));
            await insertCmd.ExecuteNonQueryAsync(ct);
        }

        await WriteAuditAsync(conn, "SYSTEM_REG", "STORE_ENCRYPTED_PII", "PiiVault", tokenId, "IdentityVerification", "SUCCESS", ct);
        return record;
    }

    public async Task<PiiPayload?> ResolveForAuthorizedPurposeAsync(
        string personTokenId,
        string actor,
        string purpose,
        CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT encrypted_payload, nonce, tag, is_purged
            FROM pii_vault
            WHERE person_token_id = $tid
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$tid", personTokenId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            await WriteAuditAsync(conn, actor, "RESOLVE_PII", "PiiVault", personTokenId, purpose, "NOT_FOUND", ct);
            return null;
        }

        if (reader.GetInt32(3) == 1)
        {
            await WriteAuditAsync(conn, actor, "RESOLVE_PII", "PiiVault", personTokenId, purpose, "DENIED_PURGED", ct);
            return null;
        }

        var payload = DecryptPayload(reader.GetString(0), reader.GetString(1), reader.GetString(2));
        await WriteAuditAsync(conn, actor, "RESOLVE_PII", "PiiVault", personTokenId, purpose, "SUCCESS", ct);
        return payload;
    }

    public async Task<bool> UpdateContactAsync(
        string personTokenId,
        string? newPhone,
        string? newEmail,
        CancellationToken ct = default)
    {
        var existing = await ResolveForAuthorizedPurposeAsync(personTokenId, "DATA_PRINCIPAL_DSR", "DPDP_CORRECTION", ct);
        if (existing is null)
        {
            return false;
        }

        var updated = existing with
        {
            PhoneNumber = string.IsNullOrWhiteSpace(newPhone) ? existing.PhoneNumber : newPhone.Trim(),
            Email = string.IsNullOrWhiteSpace(newEmail) ? existing.Email : newEmail.Trim()
        };

        var (cipher, nonce, tag) = EncryptPayload(updated);
        var contactHash = ComputeContactHash(updated.PhoneNumber, updated.Email);

        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE pii_vault
            SET encrypted_payload = $enc, nonce = $nonce, tag = $tag, contact_hash = $chash
            WHERE person_token_id = $tid AND is_purged = 0;
            """;
        cmd.Parameters.AddWithValue("$enc", cipher);
        cmd.Parameters.AddWithValue("$nonce", nonce);
        cmd.Parameters.AddWithValue("$tag", tag);
        cmd.Parameters.AddWithValue("$chash", contactHash ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$tid", personTokenId);
        var rows = await cmd.ExecuteNonQueryAsync(ct);

        await WriteAuditAsync(conn, "DATA_PRINCIPAL_DSR", "UPDATE_PII_CONTACT", "PiiVault", personTokenId, "DPDP_CORRECTION", rows > 0 ? "SUCCESS" : "NOOP", ct);
        return rows > 0;
    }

    public async Task<IReadOnlyList<(string PersonTokenId, PiiPayload Payload, DateTimeOffset CreatedAtUtc)>> FindByContactAsync(
        string mobileNumber,
        string email,
        CancellationToken ct = default)
    {
        var results = new List<(string, PiiPayload, DateTimeOffset)>();
        var targetHash = ComputeContactHash(mobileNumber, email);
        if (targetHash is null)
        {
            return results;
        }

        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT person_token_id, encrypted_payload, nonce, tag, created_at_utc
            FROM pii_vault
            WHERE is_purged = 0 AND (contact_hash = $chash OR contact_hash IS NULL)
            ORDER BY created_at_utc DESC
            LIMIT 200;
            """;
        cmd.Parameters.AddWithValue("$chash", targetHash);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var tokenId = r.GetString(0);
            var payload = DecryptPayload(r.GetString(1), r.GetString(2), r.GetString(3));
            if (NormalizePhone(payload.PhoneNumber) == NormalizePhone(mobileNumber) &&
                string.Equals(payload.Email?.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                results.Add((tokenId, payload, DateTimeOffset.Parse(r.GetString(4))));
            }
        }

        if (results.Count > 0)
        {
            await WriteAuditAsync(conn, "PUBLIC_SELF_LOOKUP", "FIND_BY_CONTACT", "PiiVault", results[0].Item1, "VisitorActivityHistory", "SUCCESS", ct);
        }

        return results;
    }

    private string? ComputeContactHash(string? phone, string? email)
    {
        var np = NormalizePhone(phone);
        var ne = (email ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(np) || string.IsNullOrWhiteSpace(ne))
        {
            return null;
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{_pepper}|CONTACT|{np}|{ne}")));
    }

    private static string NormalizePhone(string? phone) =>
        new((phone ?? string.Empty).Where(char.IsDigit).ToArray());

    public async Task<int> PurgeExpiredOrRequestedAsync(
        string? specificPersonTokenId,
        string actor,
        string reason,
        CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        if (!string.IsNullOrWhiteSpace(specificPersonTokenId))
        {
            cmd.CommandText = """
                UPDATE pii_vault
                SET encrypted_payload = 'CRYPTO_ERASED',
                    nonce = 'ERASED',
                    tag = 'ERASED',
                    masked_identifier = 'PURGED',
                    id_hash = 'ERASED_' || person_token_id,
                    is_purged = 1
                WHERE person_token_id = $tid AND is_purged = 0;
                """;
            cmd.Parameters.AddWithValue("$tid", specificPersonTokenId);
        }
        else
        {
            // Demo-friendly purge: if reason == 'POST_EVENT_PURGE_ALL', erase all non-purged PII; otherwise erase expired records
            var purgeAll = string.Equals(reason, "POST_EVENT_PURGE_ALL", StringComparison.OrdinalIgnoreCase);
            cmd.CommandText = purgeAll
                ? """
                  UPDATE pii_vault
                  SET encrypted_payload = 'CRYPTO_ERASED',
                      nonce = 'ERASED',
                      tag = 'ERASED',
                      masked_identifier = 'PURGED',
                      id_hash = 'ERASED_' || person_token_id,
                      is_purged = 1
                  WHERE is_purged = 0;
                  """
                : """
                  UPDATE pii_vault
                  SET encrypted_payload = 'CRYPTO_ERASED',
                      nonce = 'ERASED',
                      tag = 'ERASED',
                      masked_identifier = 'PURGED',
                      id_hash = 'ERASED_' || person_token_id,
                      is_purged = 1
                  WHERE is_purged = 0 AND retention_expires_at_utc <= $now;
                  """;
            if (!purgeAll)
            {
                cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            }
        }

        var count = await cmd.ExecuteNonQueryAsync(ct);
        await WriteAuditAsync(conn, actor, "CRYPTOGRAPHIC_PII_PURGE", "PiiVault", specificPersonTokenId ?? "BATCH", reason, $"PURGED_{count}_RECORDS", ct);
        return count;
    }

    public async Task<IReadOnlyList<PiiVaultRecord>> ListVaultMetadataAsync(CancellationToken ct = default)
    {
        var list = new List<PiiVaultRecord>();
        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT person_token_id, identity_type, visitor_category, id_hash, masked_identifier,
                   encrypted_payload, nonce, tag, created_at_utc, retention_expires_at_utc, is_purged
            FROM pii_vault
            ORDER BY created_at_utc DESC
            LIMIT 100;
            """;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadVaultRecord(reader));
        }

        return list;
    }

    private (string CipherBase64, string NonceBase64, string TagBase64) EncryptPayload(PiiPayload payload)
    {
        var plaintext = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize); // 12 bytes
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[AesGcm.TagByteSizes.MaxSize]; // 16 bytes

        using var aes = new AesGcm(_aesKey, AesGcm.TagByteSizes.MaxSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);

        return (Convert.ToBase64String(ciphertext), Convert.ToBase64String(nonce), Convert.ToBase64String(tag));
    }

    private PiiPayload DecryptPayload(string cipherBase64, string nonceBase64, string tagBase64)
    {
        var ciphertext = Convert.FromBase64String(cipherBase64);
        var nonce = Convert.FromBase64String(nonceBase64);
        var tag = Convert.FromBase64String(tagBase64);
        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(_aesKey, AesGcm.TagByteSizes.MaxSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);

        return JsonSerializer.Deserialize<PiiPayload>(Encoding.UTF8.GetString(plaintext))
               ?? throw new InvalidOperationException("Failed to deserialize decrypted PII payload.");
    }

    private static PiiVaultRecord ReadVaultRecord(SqliteDataReader r) =>
        new(
            r.GetString(0),
            Enum.Parse<IdentityType>(r.GetString(1)),
            Enum.Parse<VisitorCategory>(r.GetString(2)),
            r.GetString(3),
            r.GetString(4),
            r.GetString(5),
            r.GetString(6),
            r.GetString(7),
            DateTimeOffset.Parse(r.GetString(8)),
            DateTimeOffset.Parse(r.GetString(9)),
            r.GetInt32(10) == 1);

    internal static async Task WriteAuditAsync(
        SqliteConnection conn,
        string actor,
        string action,
        string resourceType,
        string resourceId,
        string purpose,
        string outcome,
        CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO audit_logs (audit_id, timestamp_utc, actor, action, resource_type, resource_id, purpose, outcome)
            VALUES ($id, $ts, $actor, $action, $rtype, $rid, $purpose, $outcome);
            """;
        cmd.Parameters.AddWithValue("$id", $"AUD-{Guid.NewGuid():N}"[..16]);
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$actor", actor);
        cmd.Parameters.AddWithValue("$action", action);
        cmd.Parameters.AddWithValue("$rtype", resourceType);
        cmd.Parameters.AddWithValue("$rid", resourceId);
        cmd.Parameters.AddWithValue("$purpose", purpose);
        cmd.Parameters.AddWithValue("$outcome", outcome);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
