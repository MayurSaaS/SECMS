using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SECMS.Domain;
using SECMS.Infrastructure.Security;
using SECMS.Infrastructure.Storage;

namespace SECMS.Infrastructure.Compliance;

public sealed class SecuritiComplianceService : ISecuritiComplianceService
{
    private readonly SecmsDatabaseInitializer _db;
    private readonly IPiiVaultService _piiVault;
    private readonly SecmsOptions _options;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<SecuritiComplianceService> _logger;

    public SecuritiComplianceService(
        SecmsDatabaseInitializer db,
        IPiiVaultService piiVault,
        IOptions<SecmsOptions> options,
        IHttpClientFactory httpFactory,
        ILogger<SecuritiComplianceService> logger)
    {
        _db = db;
        _piiVault = piiVault;
        _options = options.Value;
        _httpFactory = httpFactory;
        _logger = logger;
    }

    public ConsentNotice GetNotice(string language)
    {
        var isHindi = string.Equals(language, "hi", StringComparison.OrdinalIgnoreCase);
        return isHindi
            ? new ConsentNotice(
                "DPDP-2023-v1.0",
                "hi",
                "आपकी निजता और डेटा सुरक्षा (DPDP अधिनियम 2023)",
                "हम आपकी जानकारी केवल आपके प्रवेश पास (QR), वाटरप्रूफ रिस्टबैंड देने और किसी आपात स्थिति में आपकी सुरक्षा में मदद के लिए लेते हैं।",
                "SECMS सरकारी आयोजन प्राधिकरण",
                "dpo-secms@gov.in",
                _options.DefaultPiiRetentionDays,
                ["EventSlotBookingAndQr", "RfidWristbandIssuance", "EmergencySafetyAndMissingPersonLocator"],
                [
                    "आपका पूरा आधार या पासपोर्ट नंबर कभी भी किसी काउंटर या गेट स्क्रीन पर नहीं दिखता — केवल सुरक्षित टोकन सेव होता है।",
                    "गेट स्कैनर केवल कलाईबैंड की गिनती करते हैं, उनमें आपका नाम या फ़ोन नंबर नहीं होता।",
                    $"आयोजन समाप्त होने के {_options.DefaultPiiRetentionDays} दिनों बाद आपकी व्यक्तिगत जानकारी स्वतः स्थायी रूप से मिटा दी जाती है।",
                    "आप कभी भी अपना डेटा देख सकते हैं, मोबाइल/ईमेल सुधार सकते हैं या तुरंत हटाने का अनुरोध कर सकते हैं।"
                ])
            : new ConsentNotice(
                "DPDP-2023-v1.0",
                "en",
                "Your Privacy & Data Protection Promise (DPDP Act 2023)",
                "We collect only the details needed to verify your identity, book your visit slot, issue your waterproof wristband, and contact your emergency number if you ever need help.",
                "SECMS Government Event Authority",
                "dpo-secms@gov.in",
                _options.DefaultPiiRetentionDays,
                ["EventSlotBookingAndQr", "RfidWristbandIssuance", "EmergencySafetyAndMissingPersonLocator"],
                [
                    "Your full Aadhaar or Passport number is never stored in plain text or shown on gate screens — only a masked ID & locked safety token is kept.",
                    "Gate scanners only count wristband movement; they never know your name, gender, or phone number.",
                    $"Your personal details are automatically erased {_options.DefaultPiiRetentionDays} days after the event ends.",
                    "You stay in control: you can view your stored info, fix your current mobile/email, or delete your personal data anytime."
                ]);
    }

    public async Task<ConsentReceipt> RecordConsentAsync(
        string personTokenId,
        string language,
        IReadOnlyList<string> purposes,
        CancellationToken ct = default)
    {
        var receipt = new ConsentReceipt(
            $"CR-{Guid.NewGuid():N}"[..16].ToUpperInvariant(),
            personTokenId,
            "DPDP-2023-v1.0",
            string.IsNullOrWhiteSpace(language) ? "en" : language.ToLowerInvariant(),
            purposes.Count == 0 ? ["EventSlotBookingAndQr", "RfidWristbandIssuance"] : purposes,
            false,
            DateTimeOffset.UtcNow,
            null);

        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO consent_receipts (
                    receipt_id, person_token_id, notice_version, language,
                    granted_purposes_json, is_withdrawn, consented_at_utc, withdrawn_at_utc)
                VALUES ($id, $pid, $ver, $lang, $purposes, 0, $at, NULL);
                """;
            cmd.Parameters.AddWithValue("$id", receipt.ReceiptId);
            cmd.Parameters.AddWithValue("$pid", receipt.PersonTokenId);
            cmd.Parameters.AddWithValue("$ver", receipt.NoticeVersion);
            cmd.Parameters.AddWithValue("$lang", receipt.Language);
            cmd.Parameters.AddWithValue("$purposes", JsonSerializer.Serialize(receipt.GrantedPurposes));
            cmd.Parameters.AddWithValue("$at", receipt.ConsentedAtUtc.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await AesGcmPiiVaultService.WriteAuditAsync(
            conn, "CITIZEN", "CONSENT_GRANTED", "ConsentReceipt", receipt.ReceiptId, "DPDP_Sec6_Consent", "SUCCESS", ct);

        await EmitSecuritiWebhookAsync("dpdp.consent.recorded", receipt, ct);
        return receipt;
    }

    public async Task<ConsentReceipt?> GetConsentAsync(string personTokenId, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT receipt_id, person_token_id, notice_version, language, granted_purposes_json,
                   is_withdrawn, consented_at_utc, withdrawn_at_utc
            FROM consent_receipts
            WHERE person_token_id = $pid
            ORDER BY consented_at_utc DESC
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$pid", personTokenId);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
        {
            return null;
        }

        var purposes = JsonSerializer.Deserialize<List<string>>(r.GetString(4)) ?? [];
        return new ConsentReceipt(
            r.GetString(0),
            r.GetString(1),
            r.GetString(2),
            r.GetString(3),
            purposes,
            r.GetInt32(5) == 1,
            DateTimeOffset.Parse(r.GetString(6)),
            r.IsDBNull(7) ? null : DateTimeOffset.Parse(r.GetString(7)));
    }

    public async Task<DsrRequest> SubmitDsrAsync(
        string personTokenId,
        DsrRequestType requestType,
        string details,
        CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var dsrId = $"DSR-{Guid.NewGuid():N}"[..14].ToUpperInvariant();
        var status = "OPEN";
        DateTimeOffset? resolvedAt = null;

        // Auto-fulfill Erasure & ConsentWithdraw per DPDP Act 2023 automated workflow
        if (requestType is DsrRequestType.Erasure or DsrRequestType.ConsentWithdraw)
        {
            await _piiVault.PurgeExpiredOrRequestedAsync(personTokenId, "SECURITI_DSR_ENGINE", $"DPDP_{requestType}", ct);
            await using var vaultConn = new SqliteConnection(_db.PiiVaultConnectionString);
            await vaultConn.OpenAsync(ct);
            await using var wCmd = vaultConn.CreateCommand();
            wCmd.CommandText = """
                UPDATE consent_receipts
                SET is_withdrawn = 1, withdrawn_at_utc = $now
                WHERE person_token_id = $pid AND is_withdrawn = 0;
                """;
            wCmd.Parameters.AddWithValue("$now", now.ToString("O"));
            wCmd.Parameters.AddWithValue("$pid", personTokenId);
            await wCmd.ExecuteNonQueryAsync(ct);

            status = "COMPLETED_AUTOMATED";
            resolvedAt = now;
        }
        else if (requestType == DsrRequestType.Access)
        {
            status = "READY_FOR_DOWNLOAD";
            resolvedAt = now;
        }

        var dsr = new DsrRequest(dsrId, personTokenId, requestType, status, details, now, resolvedAt);

        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO dsr_requests (dsr_id, person_token_id, request_type, status, details, created_at_utc, resolved_at_utc)
                VALUES ($id, $pid, $type, $status, $details, $created, $resolved);
                """;
            cmd.Parameters.AddWithValue("$id", dsr.DsrId);
            cmd.Parameters.AddWithValue("$pid", dsr.PersonTokenId);
            cmd.Parameters.AddWithValue("$type", dsr.RequestType.ToString());
            cmd.Parameters.AddWithValue("$status", dsr.Status);
            cmd.Parameters.AddWithValue("$details", dsr.Details);
            cmd.Parameters.AddWithValue("$created", dsr.CreatedAtUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$resolved", resolvedAt?.ToString("O") ?? (object)DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await AesGcmPiiVaultService.WriteAuditAsync(
            conn, "DATA_PRINCIPAL", $"DSR_{requestType}", "DsrRequest", dsrId, "DPDP_Sec11_14", status, ct);

        await EmitSecuritiWebhookAsync("dpdp.dsr.processed", dsr, ct);
        return dsr;
    }

    public async Task<IReadOnlyList<DsrRequest>> ListDsrRequestsAsync(CancellationToken ct = default)
    {
        var list = new List<DsrRequest>();
        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT dsr_id, person_token_id, request_type, status, details, created_at_utc, resolved_at_utc
            FROM dsr_requests
            ORDER BY created_at_utc DESC
            LIMIT 100;
            """;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new DsrRequest(
                r.GetString(0),
                r.GetString(1),
                Enum.Parse<DsrRequestType>(r.GetString(2)),
                r.GetString(3),
                r.GetString(4),
                DateTimeOffset.Parse(r.GetString(5)),
                r.IsDBNull(6) ? null : DateTimeOffset.Parse(r.GetString(6))));
        }

        return list;
    }

    public IReadOnlyList<SecuritiDspmAsset> GetDspmDataMap() =>
    [
        new(
            "PiiVaultDB (Govt Isolated Subnet / ADV)",
            "pii_vault",
            "RESTRICTED_PII",
            true,
            "AES-256-GCM + SHA-256 Peppered Hash",
            $"Auto-purge {_options.DefaultPiiRetentionDays} days post-event",
            ["person_token_id", "id_hash", "encrypted_payload (Name, Phone, Email, DOB)", "masked_identifier"]),
        new(
            "PiiVaultDB (Govt Isolated Subnet)",
            "consent_receipts",
            "COMPLIANCE_LEDGER",
            false,
            "TLS 1.3 + TDE AES-256",
            "Retained 7 years for DPDP Audit",
            ["receipt_id", "person_token_id (Pseudonymous)", "notice_version", "granted_purposes_json"]),
        new(
            "CoreOLTP (PostgreSQL/Citus in Prod)",
            "bookings",
            "PSEUDONYMOUS_OPERATIONAL",
            false,
            "TLS 1.3 + Ed25519/HMAC-SHA256 QR",
            "Pseudonymous token only; zero raw Aadhaar/Passport",
            ["booking_id", "person_token_id (Surrogate UUID)", "slot_id", "visitor_category"]),
        new(
            "CoreOLTP (PostgreSQL/Citus in Prod)",
            "wristbands",
            "ASSET_TELEMETRY",
            false,
            "TLS 1.3",
            "Reusable hardware inventory lifecycle",
            ["tid (Factory Locked)", "epc", "status", "reuse_count"]),
        new(
            "AnalyticsOLAP (ClickHouse in Prod)",
            "movement_events",
            "ZERO_PII_ANALYTICS",
            false,
            "ZSTD Compressed + TLS 1.3",
            "Retained indefinitely for crowd cumulative reporting",
            ["event_time_utc", "zone_id", "gate_id", "direction", "tid", "visitor_category"])
    ];

    public async Task EmitSecuritiWebhookAsync(string eventType, object metadata, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_options.SecuritiWebhookUrl))
        {
            _logger.LogDebug("Securiti webhook skipped (no SecuritiWebhookUrl configured). Event={EventType}", eventType);
            return;
        }

        try
        {
            var client = _httpFactory.CreateClient("securiti");
            using var req = new HttpRequestMessage(HttpMethod.Post, _options.SecuritiWebhookUrl);
            if (!string.IsNullOrWhiteSpace(_options.SecuritiApiKey))
            {
                req.Headers.Add("X-Securiti-Api-Key", _options.SecuritiApiKey);
            }
            req.Content = JsonContent.Create(new
            {
                source = "SECMS-DotNet10",
                eventType,
                timestampUtc = DateTimeOffset.UtcNow,
                payload = metadata
            });
            using var resp = await client.SendAsync(req, ct);
            _logger.LogInformation("Dispatched Securiti webhook {EventType} -> HTTP {StatusCode}", eventType, (int)resp.StatusCode);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to dispatch Securiti webhook for {EventType}; local audit remains intact.", eventType);
        }
    }

    public async Task<IReadOnlyList<AuditLogEntry>> GetRecentAuditsAsync(int limit = 100, CancellationToken ct = default)
    {
        var list = new List<AuditLogEntry>();
        await using var conn = new SqliteConnection(_db.PiiVaultConnectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT audit_id, timestamp_utc, actor, action, resource_type, resource_id, purpose, outcome
            FROM audit_logs
            ORDER BY timestamp_utc DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new AuditLogEntry(
                r.GetString(0),
                DateTimeOffset.Parse(r.GetString(1)),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.GetString(5),
                r.GetString(6),
                r.GetString(7)));
        }

        return list;
    }
}
