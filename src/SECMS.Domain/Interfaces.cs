namespace SECMS.Domain;

public interface IIdentityVerifier
{
    IdentityType SupportedType { get; }
    Task<IdentityVerificationResult> VerifyAsync(
        string identifierOrPayload,
        string fullName,
        string? dobOrMetadata,
        VerificationMethod method,
        CancellationToken ct = default);
}

public interface IPiiVaultService
{
    Task<PiiVaultRecord> StoreIdentityAsync(
        IdentityVerificationResult verified,
        PiiPayload payload,
        int retentionDays,
        CancellationToken ct = default);

    Task<PiiPayload?> ResolveForAuthorizedPurposeAsync(
        string personTokenId,
        string actor,
        string purpose,
        CancellationToken ct = default);

    Task<bool> UpdateContactAsync(
        string personTokenId,
        string? newPhone,
        string? newEmail,
        CancellationToken ct = default);

    Task<IReadOnlyList<(string PersonTokenId, PiiPayload Payload, DateTimeOffset CreatedAtUtc)>> FindByContactAsync(
        string mobileNumber,
        string email,
        CancellationToken ct = default);

    Task<int> PurgeExpiredOrRequestedAsync(
        string? specificPersonTokenId,
        string actor,
        string reason,
        CancellationToken ct = default);

    Task<IReadOnlyList<PiiVaultRecord>> ListVaultMetadataAsync(CancellationToken ct = default);
}

public interface IQrTokenService
{
    (string Token, SignedQrPayload Payload) CreateSignedToken(BookingRecord draft, DateTimeOffset expiresAtUtc);
    bool TryValidateToken(string token, out SignedQrPayload? payload, out string? error);
    string RenderQrSvg(string token);
}

public interface ISecuritiComplianceService
{
    ConsentNotice GetNotice(string language);
    Task<ConsentReceipt> RecordConsentAsync(
        string personTokenId,
        string language,
        IReadOnlyList<string> purposes,
        CancellationToken ct = default);
    Task<ConsentReceipt?> GetConsentAsync(string personTokenId, CancellationToken ct = default);
    Task<DsrRequest> SubmitDsrAsync(
        string personTokenId,
        DsrRequestType requestType,
        string details,
        CancellationToken ct = default);
    Task<IReadOnlyList<DsrRequest>> ListDsrRequestsAsync(CancellationToken ct = default);
    IReadOnlyList<SecuritiDspmAsset> GetDspmDataMap();
    Task EmitSecuritiWebhookAsync(string eventType, object metadata, CancellationToken ct = default);
    Task<IReadOnlyList<AuditLogEntry>> GetRecentAuditsAsync(int limit = 100, CancellationToken ct = default);
}

public interface IRfidHardwareAdapter
{
    string AdapterMode { get; }
    Task<IReadOnlyList<MovementEvent>> NormalizeRawReadsAsync(
        IEnumerable<RawRfidRead> rawReads,
        CancellationToken ct = default);
}

public interface ICaptchaService
{
    (string ChallengeId, string SvgMarkup, string PromptHint) GenerateChallenge();
    bool ValidateAndConsume(string challengeId, string userAnswer);
}

public interface IOtpVerificationService
{
    (string OtpToken, string SandboxPreviewCode) IssueOtp(string channel, string destination);
    bool VerifyOtp(string otpToken, string code, string expectedDestination);
}

public sealed record RawRfidRead(
    string GateId,
    string Tid,
    int RssiDbm,
    DateTimeOffset ObservedAtUtc,
    string Protocol);
