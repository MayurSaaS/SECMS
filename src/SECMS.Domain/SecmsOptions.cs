namespace SECMS.Domain;

public sealed class SecmsOptions
{
    public const string SectionName = "Secms";

    public string PiiVaultDbPath { get; set; } = "data/secms_pii_vault.db";
    public string CoreAnalyticsDbPath { get; set; } = "data/secms_core_analytics.db";
    public string MasterAesKeyBase64 { get; set; } = "c2VjbXMtZGVtby1hZXMtMjU2LWtleS1mb3ItcG9jLTE="; // 32-byte demo key (override via env/HSM in prod)
    public string IdHashPepper { get; set; } = "SECMS_GOV_INDIA_PEPPER_2026_V1";
    public string QrSigningSecret { get; set; } = "SECMS_QR_HMAC_256_SECRET_KEY_2026_REPLACE_WITH_ED25519_HSM";
    public int DefaultPiiRetentionDays { get; set; } = 15;
    public int EdgeDedupCooldownSeconds { get; set; } = 8;
    public string? SecuritiWebhookUrl { get; set; }
    public string? SecuritiApiKey { get; set; }
}
