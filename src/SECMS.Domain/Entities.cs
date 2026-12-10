namespace SECMS.Domain;

public enum IdentityType
{
    AadhaarUid,
    NriPassport
}

public enum VerificationMethod
{
    AadhaarOfflineXml,
    AadhaarSandboxOtp,
    PassportMrzOcr,
    PassportSandbox
}

public enum VisitorCategory
{
    Domestic,
    Nri
}

public enum BookingStatus
{
    Booked,
    Issued,
    Completed,
    Cancelled
}

public enum WristbandStatus
{
    InStock,
    AssignedToCounter,
    Active,
    Returned,
    Sanitizing,
    Retired
}

public enum MovementDirection
{
    In,
    Out
}

public enum DsrRequestType
{
    Access,
    Correction,
    Erasure,
    ConsentWithdraw,
    Grievance
}

public enum StaffRole
{
    CounterOperator,
    CommandCenter,
    AdminDpo
}

public sealed record StaffUser(
    string LoginId,
    string FullName,
    StaffRole Role,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastLoginUtc);

public sealed record EventMaster(
    string EventId,
    string Title,
    string Description,
    string EventDates,
    string VenueName,
    string VenueAddress,
    string VenueSize,
    string VenueHighlights,
    string ExpectedFootfall,
    string FloorPlanNotes,
    string? FloorPlanImageUrl,
    bool IsActive,
    DateTimeOffset UpdatedAtUtc,
    string EventArea1Name = "Main Stage & Keynote Arena",
    string EventArea2Name = "Tech Pods & Innovation Hub",
    string EventArea3Name = "Cultural & Networking Arena",
    string FoodCounter1Name = "North Refreshment & Water Court",
    string FoodCounter2Name = "Central Dining & Beverage Plaza",
    string FoodCounter3Name = "South Food & Rest Court");

public sealed record ConsentNotice(
    string Version,
    string Language,
    string Title,
    string Summary,
    string DataFiduciary,
    string DpoEmail,
    int RetentionDaysAfterEvent,
    IReadOnlyList<string> Purposes,
    IReadOnlyList<string> LaymanHighlights);

public sealed record ConsentReceipt(
    string ReceiptId,
    string PersonTokenId,
    string NoticeVersion,
    string Language,
    IReadOnlyList<string> GrantedPurposes,
    bool IsWithdrawn,
    DateTimeOffset ConsentedAtUtc,
    DateTimeOffset? WithdrawnAtUtc);

public sealed record VerificationStepStatus(
    string StepName,
    string Status,
    string LaymanDetail);

public sealed record IdentityVerificationResult(
    bool IsValid,
    IdentityType IdentityType,
    VisitorCategory VisitorCategory,
    VerificationMethod Method,
    string MaskedIdentifier,
    string SaltedHash,
    string VerifiedDisplayName,
    string CountryCode,
    string VerificationRef,
    string? ErrorMessage = null,
    IReadOnlyList<VerificationStepStatus>? Steps = null);

public sealed record PiiVaultRecord(
    string PersonTokenId,
    IdentityType IdentityType,
    VisitorCategory VisitorCategory,
    string IdHash,
    string MaskedIdentifier,
    string EncryptedPayloadBase64,
    string NonceBase64,
    string TagBase64,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset RetentionExpiresAtUtc,
    bool IsPurged);

public sealed record PiiPayload(
    string FullName,
    string Gender,
    string PhoneNumber,
    string? Email,
    string EmergencyContactName,
    string EmergencyContactPhone,
    string? GroupId,
    string? GroupName,
    string MaskedIdentifier,
    string CountryCode,
    string? DateOfBirth,
    string VerificationRef,
    bool MobileVerified,
    bool EmailVerified,
    string? BloodGroup = null,
    string? MedicalHistory = null);

public sealed record TimeSlot(
    string SlotId,
    DateOnly VisitDate,
    string WindowLabel,
    string GateCode,
    int TotalCapacity,
    int ReservedCount)
{
    public int RemainingCapacity => Math.Max(0, TotalCapacity - ReservedCount);
}

public sealed record BookingRecord(
    string BookingId,
    string PersonTokenId,
    VisitorCategory VisitorCategory,
    string? GroupId,
    string SlotId,
    DateOnly VisitDate,
    string GateCode,
    string QrJti,
    string SignedQrToken,
    BookingStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? IssuedAtUtc);

public sealed record SignedQrPayload(
    string Jti,
    string BookingId,
    string SlotId,
    string VisitDate,
    string GateCode,
    string VisitorCategory,
    string TokenPrefix,
    long IssuedAtUnix,
    long ExpiresAtUnix,
    string Signature);

public sealed record WristbandRecord(
    string Tid,
    string Epc,
    string BatchId,
    string HardwareType,
    string WaterproofRating,
    WristbandStatus Status,
    int ReuseCount,
    string? ActiveBookingId,
    string? CounterId,
    DateTimeOffset? LastIssuedAtUtc,
    DateTimeOffset? LastSanitizedAtUtc);

public sealed record VenueZone(
    string ZoneId,
    string Name,
    int MaxCapacity,
    int WarningThresholdPct,
    int CriticalThresholdPct,
    bool EntryStopped = false,
    string? EntryStopReason = null);

public sealed record RfidGate(
    string GateId,
    string ZoneId,
    string Name,
    MovementDirection DefaultDirection,
    string ReaderProtocol);

public sealed record MovementEvent(
    string EventId,
    DateTimeOffset EventTimeUtc,
    string ZoneId,
    string GateId,
    MovementDirection Direction,
    string Tid,
    string SlotId,
    VisitorCategory VisitorCategory,
    string Source);

public sealed record ZoneOccupancySnapshot(
    string ZoneId,
    string ZoneName,
    int CurrentOccupancy,
    int MaxCapacity,
    double OccupancyPercent,
    string AlertLevel,
    bool EntryStopped,
    string? EntryStopReason,
    long TotalIn,
    long TotalOut,
    DateTimeOffset UpdatedAtUtc);

public sealed record DsrRequest(
    string DsrId,
    string PersonTokenId,
    DsrRequestType RequestType,
    string Status,
    string Details,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ResolvedAtUtc);

public sealed record AuditLogEntry(
    string AuditId,
    DateTimeOffset TimestampUtc,
    string Actor,
    string Action,
    string ResourceType,
    string ResourceId,
    string Purpose,
    string Outcome);

public sealed record SecuritiDspmAsset(
    string StoreName,
    string TableOrTopic,
    string Classification,
    bool ContainsPii,
    string EncryptionStandard,
    string RetentionPolicy,
    IReadOnlyList<string> TaggedFields);

public sealed record CumulativeReportSummary(
    DateTimeOffset GeneratedAtUtc,
    long TotalRegistrations,
    long TotalBookings,
    long DomesticBookings,
    long NriBookings,
    long TotalWristbandsInPool,
    long ActiveWristbands,
    long ReusableReturnedCount,
    long SanitizedCount,
    long TotalReuseCycles,
    long TotalMovementEvents,
    long ActiveCrowdHeadcount,
    IReadOnlyList<ZoneOccupancySnapshot> Zones,
    IReadOnlyDictionary<string, long> HourlyIssuanceCounts,
    IReadOnlyDictionary<string, long> HourlyMovementCounts);
