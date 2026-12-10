using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.SignalR;
using SECMS.Api.Hubs;
using SECMS.Domain;
using SECMS.Infrastructure.Admin;
using SECMS.Infrastructure.Booking;
using SECMS.Infrastructure.Compliance;
using SECMS.Infrastructure.Identity;
using SECMS.Infrastructure.Qr;
using SECMS.Infrastructure.Reporting;
using SECMS.Infrastructure.Rfid;
using SECMS.Infrastructure.Security;
using SECMS.Infrastructure.Storage;
using SECMS.Infrastructure.Tracking;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<SecmsOptions>(builder.Configuration.GetSection(SecmsOptions.SectionName));
builder.Services.AddHttpClient("securiti", c => c.Timeout = TimeSpan.FromSeconds(5));
builder.Services.AddSignalR();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "secms_auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.LoginPath = "/login.html";
        options.AccessDeniedPath = "/login.html";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Events = new CookieAuthenticationEvents
        {
            OnRedirectToLogin = ctx =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/hubs"))
                {
                    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return ctx.Response.WriteAsJsonAsync(new { error = "Authentication required. Please log in." });
                }
                ctx.Response.Redirect("/login.html");
                return Task.CompletedTask;
            },
            OnRedirectToAccessDenied = ctx =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/hubs"))
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return ctx.Response.WriteAsJsonAsync(new { error = "Access denied for your assigned role." });
                }
                ctx.Response.Redirect("/login.html");
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorizationBuilder()
    .AddPolicy("CounterAccess", p => p.RequireRole(nameof(StaffRole.CounterOperator), nameof(StaffRole.AdminDpo)))
    .AddPolicy("CommandAccess", p => p.RequireRole(nameof(StaffRole.CommandCenter), nameof(StaffRole.AdminDpo)))
    .AddPolicy("AdminDpoAccess", p => p.RequireRole(nameof(StaffRole.AdminDpo)));

builder.Services.AddSingleton<SecmsDatabaseInitializer>();
builder.Services.AddSingleton<StaffAuthService>();
builder.Services.AddSingleton<IPiiVaultService, AesGcmPiiVaultService>();
builder.Services.AddSingleton<ISecuritiComplianceService, SecuritiComplianceService>();
builder.Services.AddSingleton<IIdentityVerifier, AadhaarIdentityVerifier>();
builder.Services.AddSingleton<IIdentityVerifier, NriPassportIdentityVerifier>();
builder.Services.AddSingleton<IQrTokenService, SignedQrTokenService>();
builder.Services.AddSingleton<PublicCaptchaService>();
builder.Services.AddSingleton<ICaptchaService>(sp => sp.GetRequiredService<PublicCaptchaService>());
builder.Services.AddSingleton<OtpVerificationService>();
builder.Services.AddSingleton<IOtpVerificationService>(sp => sp.GetRequiredService<OtpVerificationService>());
builder.Services.AddSingleton<SlotBookingService>();
builder.Services.AddSingleton<WristbandIssuanceService>();
builder.Services.AddSingleton<RfidEdgeIngestionService>();
builder.Services.AddSingleton<IRfidHardwareAdapter>(sp => sp.GetRequiredService<RfidEdgeIngestionService>());
builder.Services.AddSingleton<CrowdSimulatorService>();
builder.Services.AddSingleton<CumulativeReportService>();
builder.Services.AddSingleton<AdminMasterService>();

builder.Services.AddHostedService<MovementChannelConsumer>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<CrowdSimulatorService>());

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var dbInit = scope.ServiceProvider.GetRequiredService<SecmsDatabaseInitializer>();
    await dbInit.InitializeAsync();
    var ingestion = scope.ServiceProvider.GetRequiredService<RfidEdgeIngestionService>();
    await ingestion.WarmupMetadataAsync();

    var hub = scope.ServiceProvider.GetRequiredService<IHubContext<CrowdTelemetryHub>>();
    ingestion.OnSnapshotsUpdated += snapshots =>
        hub.Clients.All.SendAsync("ZoneSnapshots", snapshots);
}

app.UseAuthentication();
app.UseAuthorization();

// Enforce login redirect for staff portal (/staff.html, /app.js) while keeping public home (/, /index.html), /register.html & /login.html open
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? string.Empty;
    if (path.Equals("/staff.html", StringComparison.OrdinalIgnoreCase))
    {
        if (ctx.User.Identity?.IsAuthenticated != true)
        {
            ctx.Response.Redirect("/login.html");
            return;
        }
    }
    else if (path.Equals("/app.js", StringComparison.OrdinalIgnoreCase))
    {
        if (ctx.User.Identity?.IsAuthenticated != true)
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
    }

    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapHub<CrowdTelemetryHub>("/hubs/crowd").RequireAuthorization("CommandAccess");

app.MapGet("/api/health", () => Results.Ok(new
{
    status = "UP",
    system = "SECMS (.NET 10)",
    dpdpCompliance = "DPDP Act 2023 + Securiti Ready",
    timestampUtc = DateTimeOffset.UtcNow
})).AllowAnonymous();

// ---------- Staff Authentication & Session ----------
app.MapPost("/api/auth/login", async (LoginRequest req, StaffAuthService auth, HttpContext http, CancellationToken ct) =>
{
    var (ok, user, err) = await auth.AuthenticateAsync(req.LoginId, req.Password, ct);
    if (!ok || user is null)
    {
        return Results.Json(new { authenticated = false, error = err ?? "Invalid credentials." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    var claims = new List<Claim>
    {
        new(ClaimTypes.NameIdentifier, user.LoginId),
        new(ClaimTypes.Name, user.FullName),
        new(ClaimTypes.Role, user.Role.ToString())
    };
    var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
    var principal = new ClaimsPrincipal(identity);

    await http.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        principal,
        new AuthenticationProperties { IsPersistent = true });

    return Results.Ok(new
    {
        authenticated = true,
        user = new
        {
            user.LoginId,
            user.FullName,
            role = user.Role.ToString()
        }
    });
}).AllowAnonymous();

app.MapPost("/api/auth/logout", async (HttpContext http) =>
{
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Ok(new { loggedOut = true });
}).AllowAnonymous();

app.MapGet("/api/auth/me", (ClaimsPrincipal user) =>
{
    var loginId = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
    var fullName = user.FindFirstValue(ClaimTypes.Name) ?? string.Empty;
    var role = user.FindFirstValue(ClaimTypes.Role) ?? string.Empty;
    return Results.Ok(new { authenticated = true, loginId, fullName, role });
}).RequireAuthorization();

// ---------- Public CAPTCHA, Mobile/Email OTP & ID Verification Preview (Anonymous for Public Self-Registration) ----------
app.MapGet("/api/public/captcha", (ICaptchaService captcha) =>
{
    var (id, svg, hint) = captcha.GenerateChallenge();
    return Results.Ok(new { challengeId = id, svg, hint });
}).AllowAnonymous();

app.MapGet("/api/public/overview", async (
    SlotBookingService booking,
    RfidEdgeIngestionService ingestion,
    ISecuritiComplianceService compliance,
    AdminMasterService admin,
    CancellationToken ct) =>
{
    var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
    var slots = await booking.GetSlotsAsync(today, ct);
    var zones = ingestion.GetLiveZoneSnapshots().Select(z => new
    {
        z.ZoneId,
        z.ZoneName,
        z.MaxCapacity,
        status = z.EntryStopped ? "Entry Temporarily Paused" : z.AlertLevel == "CRITICAL" ? "Busy / Near Full" : "Open & Smooth",
        z.EntryStopped
    });
    var notice = compliance.GetNotice("en");
    var activeEvent = await admin.GetActiveEventAsync(ct);
    return Results.Ok(new { visitDate = today.ToString("yyyy-MM-dd"), activeEvent, slots, zones, privacyHighlights = notice.LaymanHighlights });
}).AllowAnonymous();

app.MapPost("/api/public/my-history", async (
    PublicHistoryRequest req,
    ICaptchaService captcha,
    IPiiVaultService vault,
    AdminMasterService admin,
    IQrTokenService qrService,
    ISecuritiComplianceService compliance,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.CaptchaChallengeId) ||
        string.IsNullOrWhiteSpace(req.CaptchaAnswer) ||
        !captcha.ValidateAndConsume(req.CaptchaChallengeId, req.CaptchaAnswer))
    {
        return Results.BadRequest(new { error = "Security CAPTCHA verification failed or expired. Please refresh and try again." });
    }

    if (string.IsNullOrWhiteSpace(req.MobileNumber) || string.IsNullOrWhiteSpace(req.Email))
    {
        return Results.BadRequest(new { error = "Both registered Mobile Number and Email ID are required." });
    }

    var matches = await vault.FindByContactAsync(req.MobileNumber, req.Email, ct);
    if (matches.Count == 0)
    {
        return Results.NotFound(new { error = "No active registration found matching both that Mobile Number and Email ID." });
    }

    var histories = new List<object>();
    foreach (var (tokenId, payload, createdAt) in matches)
    {
        histories.Add(await admin.GetVisitorFullHistoryAsync(tokenId, payload, createdAt, qrService, compliance, ct));
    }

    return Results.Ok(new { count = histories.Count, profiles = histories });
}).AllowAnonymous();

app.MapPost("/api/public/send-otp", (SendOtpRequest req, IOtpVerificationService otp) =>
{
    if (string.IsNullOrWhiteSpace(req.Destination))
    {
        return Results.BadRequest(new { error = "Destination mobile or email is required." });
    }
    var (token, preview) = otp.IssueOtp(req.Channel, req.Destination);
    return Results.Ok(new
    {
        otpToken = token,
        channel = req.Channel,
        destination = req.Destination,
        sandboxOtpPreview = preview,
        message = $"OTP sent to {req.Destination} (Sandbox POC preview code: {preview})"
    });
}).AllowAnonymous();

app.MapPost("/api/public/verify-otp", (VerifyOtpRequest req, IOtpVerificationService otp) =>
{
    var valid = otp.VerifyOtp(req.OtpToken, req.Code, req.Destination);
    return valid
        ? Results.Ok(new { verified = true, destination = req.Destination })
        : Results.BadRequest(new { verified = false, error = "Invalid or expired OTP code." });
}).AllowAnonymous();

app.MapPost("/api/public/verify-id-preview", async (
    VerifyIdPreviewRequest req,
    IEnumerable<IIdentityVerifier> verifiers,
    CancellationToken ct) =>
{
    var verifier = verifiers.FirstOrDefault(v => v.SupportedType == req.IdentityType);
    if (verifier is null)
    {
        return Results.BadRequest(new { isValid = false, error = "Unsupported identity type." });
    }

    var res = await verifier.VerifyAsync(req.IdentifierOrPayload, req.FullName, req.Metadata, req.VerificationMethod, ct);
    return res.IsValid
        ? Results.Ok(new
        {
            res.IsValid,
            res.MaskedIdentifier,
            res.VerifiedDisplayName,
            res.CountryCode,
            res.VerificationRef,
            visitorCategory = res.VisitorCategory.ToString(),
            steps = res.Steps ?? []
        })
        : Results.BadRequest(new { res.IsValid, error = res.ErrorMessage });
}).AllowAnonymous();

// ---------- DPDP Act 2023 & Securiti Compliance ----------
app.MapGet("/api/dpdp/notice", (string? lang, ISecuritiComplianceService compliance) =>
    Results.Ok(compliance.GetNotice(lang ?? "en"))).AllowAnonymous();

app.MapGet("/api/dpdp/dspm-map", (ISecuritiComplianceService compliance) =>
    Results.Ok(compliance.GetDspmDataMap())).RequireAuthorization("AdminDpoAccess");

app.MapGet("/api/dpdp/consent/{personTokenId}", async (string personTokenId, ISecuritiComplianceService compliance, CancellationToken ct) =>
{
    var receipt = await compliance.GetConsentAsync(personTokenId, ct);
    return receipt is null ? Results.NotFound() : Results.Ok(receipt);
}).RequireAuthorization("AdminDpoAccess");

app.MapPost("/api/dpdp/dsr", async (DsrSubmitRequest req, ISecuritiComplianceService compliance, IPiiVaultService vault, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.PersonTokenId))
    {
        return Results.BadRequest(new { error = "PersonTokenId is required." });
    }

    PiiPayload? accessData = null;
    if (req.RequestType == DsrRequestType.Access)
    {
        accessData = await vault.ResolveForAuthorizedPurposeAsync(req.PersonTokenId, "DATA_PRINCIPAL_DSR", "DPDP_Sec11_Access", ct);
    }
    else if (req.RequestType == DsrRequestType.Correction)
    {
        await vault.UpdateContactAsync(req.PersonTokenId, req.NewPhone, req.NewEmail, ct);
    }

    var dsr = await compliance.SubmitDsrAsync(req.PersonTokenId, req.RequestType, req.Details ?? string.Empty, ct);
    return Results.Ok(new { dsr, accessData });
}).RequireAuthorization("AdminDpoAccess");

app.MapGet("/api/dpdp/dsr", async (ISecuritiComplianceService compliance, CancellationToken ct) =>
    Results.Ok(await compliance.ListDsrRequestsAsync(ct))).RequireAuthorization("AdminDpoAccess");

app.MapPost("/api/dpdp/purge", async (PurgeRequest? req, IPiiVaultService vault, ISecuritiComplianceService compliance, ClaimsPrincipal user, CancellationToken ct) =>
{
    var actor = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "DPO_ADMIN";
    var reason = string.IsNullOrWhiteSpace(req?.Reason) ? "POST_EVENT_PURGE_ALL" : req!.Reason!;
    var count = await vault.PurgeExpiredOrRequestedAsync(req?.PersonTokenId, actor, reason, ct);
    await compliance.EmitSecuritiWebhookAsync("dpdp.retention.purge", new { count, reason }, ct);
    return Results.Ok(new { purgedRecords = count, reason });
}).RequireAuthorization("AdminDpoAccess");

app.MapGet("/api/dpdp/vault", async (IPiiVaultService vault, CancellationToken ct) =>
    Results.Ok(await vault.ListVaultMetadataAsync(ct))).RequireAuthorization("AdminDpoAccess");

app.MapGet("/api/dpdp/audits", async (int? limit, ISecuritiComplianceService compliance, CancellationToken ct) =>
    Results.Ok(await compliance.GetRecentAuditsAsync(limit ?? 100, ct))).RequireAuthorization("AdminDpoAccess");

// ---------- Registration, Verification & Advance Slot Booking ----------
app.MapGet("/api/slots", async (string? date, SlotBookingService booking, CancellationToken ct) =>
{
    DateOnly? parsedDate = DateOnly.TryParse(date, out var d) ? d : null;
    return Results.Ok(await booking.GetSlotsAsync(parsedDate, ct));
}).AllowAnonymous();

app.MapPost("/api/register-and-book", async (
    RegisterAndBookRequest req,
    IEnumerable<IIdentityVerifier> verifiers,
    IPiiVaultService vault,
    ISecuritiComplianceService compliance,
    SlotBookingService bookingService,
    IQrTokenService qrService,
    ICaptchaService captcha,
    OtpVerificationService otpService,
    CancellationToken ct) =>
{
    if (!req.ConsentAccepted)
    {
        return Results.BadRequest(new { error = "Explicit DPDP Act 2023 consent is mandatory before collecting identity data." });
    }

    if (req.IsPublicSelfRegistration)
    {
        if (string.IsNullOrWhiteSpace(req.CaptchaChallengeId) ||
            string.IsNullOrWhiteSpace(req.CaptchaAnswer) ||
            !captcha.ValidateAndConsume(req.CaptchaChallengeId, req.CaptchaAnswer))
        {
            return Results.BadRequest(new { error = "CAPTCHA verification failed or expired. Please refresh CAPTCHA and retry." });
        }

        if (string.IsNullOrWhiteSpace(req.MobileOtpToken) || !otpService.IsTokenVerifiedFor(req.MobileOtpToken, req.PhoneNumber))
        {
            return Results.BadRequest(new { error = "Current mobile number must be verified via OTP before registration." });
        }

        if (string.IsNullOrWhiteSpace(req.Email) ||
            string.IsNullOrWhiteSpace(req.EmailOtpToken) ||
            !otpService.IsTokenVerifiedFor(req.EmailOtpToken, req.Email))
        {
            return Results.BadRequest(new { error = "Current email address must be verified via OTP before registration." });
        }
    }

    var verifier = verifiers.FirstOrDefault(v => v.SupportedType == req.IdentityType);
    if (verifier is null)
    {
        return Results.BadRequest(new { error = $"Unsupported identity type: {req.IdentityType}" });
    }

    var verified = await verifier.VerifyAsync(req.IdentifierOrPayload, req.FullName, req.Metadata, req.VerificationMethod, ct);
    if (!verified.IsValid)
    {
        return Results.BadRequest(new { error = verified.ErrorMessage ?? "Identity verification failed." });
    }

    var groupId = string.IsNullOrWhiteSpace(req.GroupId)
        ? $"GRP-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}"
        : req.GroupId.Trim().ToUpperInvariant();

    var piiPayload = new PiiPayload(
        verified.VerifiedDisplayName,
        string.IsNullOrWhiteSpace(req.Gender) ? "Prefer not to say" : req.Gender.Trim(),
        req.PhoneNumber.Trim(),
        req.Email?.Trim(),
        string.IsNullOrWhiteSpace(req.EmergencyContactName) ? "Family / Emergency Contact" : req.EmergencyContactName.Trim(),
        string.IsNullOrWhiteSpace(req.EmergencyContactPhone) ? req.PhoneNumber.Trim() : req.EmergencyContactPhone.Trim(),
        groupId,
        string.IsNullOrWhiteSpace(req.GroupName) ? "Individual / Family" : req.GroupName.Trim(),
        verified.MaskedIdentifier,
        verified.CountryCode,
        req.DateOfBirth,
        verified.VerificationRef,
        MobileVerified: req.IsPublicSelfRegistration || req.MobileVerifiedByOperator,
        EmailVerified: req.IsPublicSelfRegistration || !string.IsNullOrWhiteSpace(req.Email),
        BloodGroup: string.IsNullOrWhiteSpace(req.BloodGroup) ? "Unknown" : req.BloodGroup.Trim(),
        MedicalHistory: string.IsNullOrWhiteSpace(req.MedicalHistory) ? "None reported" : req.MedicalHistory.Trim());

    var vaultRecord = await vault.StoreIdentityAsync(verified, piiPayload, retentionDays: 15, ct);
    var consentReceipt = await compliance.RecordConsentAsync(
        vaultRecord.PersonTokenId,
        req.Language ?? "en",
        req.GrantedPurposes ?? ["EventSlotBookingAndQr", "RfidWristbandIssuance", "EmergencySafetyAndMissingPersonLocator"],
        ct);

    var (ok, booking, err) = await bookingService.CreateBookingAsync(
        vaultRecord.PersonTokenId,
        verified.VisitorCategory,
        req.SlotId,
        groupId,
        ct);

    if (!ok || booking is null)
    {
        return Results.BadRequest(new { error = err ?? "Booking failed." });
    }

    var qrSvg = qrService.RenderQrSvg(booking.SignedQrToken);
    return Results.Ok(new
    {
        personTokenId = vaultRecord.PersonTokenId,
        maskedIdentifier = verified.MaskedIdentifier,
        verifiedDisplayName = verified.VerifiedDisplayName,
        gender = piiPayload.Gender,
        emergencyContactName = piiPayload.EmergencyContactName,
        emergencyContactPhone = piiPayload.EmergencyContactPhone,
        bloodGroup = piiPayload.BloodGroup,
        medicalHistory = piiPayload.MedicalHistory,
        groupId,
        groupName = piiPayload.GroupName,
        visitorCategory = verified.VisitorCategory.ToString(),
        countryCode = verified.CountryCode,
        verificationMethod = verified.Method.ToString(),
        verificationSteps = verified.Steps ?? [],
        consentReceiptId = consentReceipt.ReceiptId,
        booking,
        qrSvg
    });
}).AllowAnonymous();

// Authorised Counter User: Register walk-in visitor & immediately issue RFID wristband
app.MapPost("/api/counter/register-and-issue", async (
    CounterRegisterAndIssueRequest req,
    IEnumerable<IIdentityVerifier> verifiers,
    IPiiVaultService vault,
    ISecuritiComplianceService compliance,
    SlotBookingService bookingService,
    WristbandIssuanceService rfid,
    CancellationToken ct) =>
{
    if (!req.ConsentAccepted)
    {
        return Results.BadRequest(new { error = "Visitor DPDP consent acknowledgment is mandatory at counter." });
    }

    var verifier = verifiers.FirstOrDefault(v => v.SupportedType == req.IdentityType);
    if (verifier is null)
    {
        return Results.BadRequest(new { error = "Unsupported identity type." });
    }

    var verified = await verifier.VerifyAsync(req.IdentifierOrPayload, req.FullName, req.Metadata, req.VerificationMethod, ct);
    if (!verified.IsValid)
    {
        return Results.BadRequest(new { error = verified.ErrorMessage ?? "ID verification failed." });
    }

    var groupId = string.IsNullOrWhiteSpace(req.GroupId)
        ? $"GRP-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}"
        : req.GroupId.Trim().ToUpperInvariant();

    var piiPayload = new PiiPayload(
        verified.VerifiedDisplayName,
        string.IsNullOrWhiteSpace(req.Gender) ? "Prefer not to say" : req.Gender.Trim(),
        req.PhoneNumber.Trim(),
        req.Email?.Trim(),
        string.IsNullOrWhiteSpace(req.EmergencyContactName) ? "Emergency Contact" : req.EmergencyContactName.Trim(),
        string.IsNullOrWhiteSpace(req.EmergencyContactPhone) ? req.PhoneNumber.Trim() : req.EmergencyContactPhone.Trim(),
        groupId,
        string.IsNullOrWhiteSpace(req.GroupName) ? "Counter Walk-In" : req.GroupName.Trim(),
        verified.MaskedIdentifier,
        verified.CountryCode,
        req.DateOfBirth,
        verified.VerificationRef,
        MobileVerified: true,
        EmailVerified: !string.IsNullOrWhiteSpace(req.Email),
        BloodGroup: string.IsNullOrWhiteSpace(req.BloodGroup) ? "Unknown" : req.BloodGroup.Trim(),
        MedicalHistory: string.IsNullOrWhiteSpace(req.MedicalHistory) ? "None reported" : req.MedicalHistory.Trim());

    var vaultRecord = await vault.StoreIdentityAsync(verified, piiPayload, retentionDays: 15, ct);
    var consentReceipt = await compliance.RecordConsentAsync(vaultRecord.PersonTokenId, req.Language ?? "en", ["EventSlotBookingAndQr", "RfidWristbandIssuance"], ct);

    var (bkOk, booking, bkErr) = await bookingService.CreateBookingAsync(vaultRecord.PersonTokenId, verified.VisitorCategory, req.SlotId, groupId, ct);
    if (!bkOk || booking is null)
    {
        return Results.BadRequest(new { error = bkErr ?? "Slot booking failed." });
    }

    var (issued, wristband, _, issueErr) = await rfid.IssueByQrAsync(booking.SignedQrToken, req.Tid, req.CounterId ?? "COUNTER-01", ct);
    if (!issued || wristband is null)
    {
        return Results.BadRequest(new { error = issueErr ?? "Wristband issuance failed.", booking });
    }

    return Results.Ok(new
    {
        personTokenId = vaultRecord.PersonTokenId,
        verifiedDisplayName = verified.VerifiedDisplayName,
        maskedIdentifier = verified.MaskedIdentifier,
        bloodGroup = piiPayload.BloodGroup,
        medicalHistory = piiPayload.MedicalHistory,
        groupId,
        consentReceiptId = consentReceipt.ReceiptId,
        booking,
        wristband
    });
}).RequireAuthorization("CounterAccess");

app.MapGet("/api/bookings", async (int? limit, SlotBookingService booking, CancellationToken ct) =>
    Results.Ok(await booking.GetRecentBookingsAsync(limit ?? 50, ct))).RequireAuthorization("CounterAccess");

app.MapGet("/api/bookings/{bookingId}", async (string bookingId, SlotBookingService booking, IQrTokenService qr, CancellationToken ct) =>
{
    var b = await booking.GetBookingAsync(bookingId, ct);
    return b is null ? Results.NotFound() : Results.Ok(new { booking = b, qrSvg = qr.RenderQrSvg(b.SignedQrToken) });
}).RequireAuthorization("CounterAccess");

app.MapGet("/api/bookings/{bookingId}/qr.svg", async (string bookingId, SlotBookingService booking, IQrTokenService qr, CancellationToken ct) =>
{
    var b = await booking.GetBookingAsync(bookingId, ct);
    return b is null ? Results.NotFound() : Results.Content(qr.RenderQrSvg(b.SignedQrToken), "image/svg+xml");
}).RequireAuthorization("CounterAccess");

app.MapPost("/api/qr/verify", (QrVerifyRequest req, IQrTokenService qr) =>
{
    var valid = qr.TryValidateToken(req.QrToken, out var payload, out var error);
    return Results.Ok(new { valid, payload, error });
}).RequireAuthorization("CounterAccess");

// ---------- RFID Wristband Issuance & Reusable Lifecycle ----------
app.MapPost("/api/wristbands/issue", async (IssueWristbandRequest req, WristbandIssuanceService rfid, CancellationToken ct) =>
{
    var (ok, wristband, qrPayload, err) = await rfid.IssueByQrAsync(req.QrToken, req.Tid, req.CounterId ?? "COUNTER-01", ct);
    return ok
        ? Results.Ok(new { issued = true, wristband, qrPayload })
        : Results.BadRequest(new { issued = false, error = err, qrPayload });
}).RequireAuthorization("CounterAccess");

app.MapPost("/api/wristbands/{tid}/return", async (string tid, WristbandIssuanceService rfid, CancellationToken ct) =>
{
    var (ok, wb, err) = await rfid.ReturnWristbandAsync(tid, ct);
    return ok ? Results.Ok(wb) : Results.BadRequest(new { error = err });
}).RequireAuthorization("CounterAccess");

app.MapPost("/api/wristbands/sanitize", async (SanitizeRequest? req, WristbandIssuanceService rfid, CancellationToken ct) =>
{
    var count = await rfid.SanitizeAndReprovisionAsync(req?.Tid, ct);
    return Results.Ok(new { sanitizedAndReprovisioned = count });
}).RequireAuthorization("CounterAccess");

app.MapGet("/api/wristbands", async (WristbandStatus? status, int? limit, WristbandIssuanceService rfid, CancellationToken ct) =>
    Results.Ok(await rfid.ListWristbandsAsync(status, limit ?? 120, ct))).RequireAuthorization("CounterAccess");

app.MapGet("/api/wristbands/locate", async (string query, string? purpose, ClaimsPrincipal user, WristbandIssuanceService rfid, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(query))
    {
        return Results.BadRequest(new { error = "Provide Booking ID (BKG-...) or Wristband TID." });
    }
    var actor = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "COMMAND_OPERATOR";
    var result = await rfid.LocateVisitorLastSeenAsync(
        query,
        actor,
        purpose ?? "EmergencyCrowdSafetyLookup",
        ct);
    return result is null ? Results.NotFound(new { error = "No active or historical wristband binding found." }) : Results.Ok(result);
}).RequireAuthorization("CommandAccess");

// ---------- Command & Control Center (Live Track, Search Anyone, History, Zone Hold) ----------
app.MapGet("/api/command/active-wristbands", async (string? zoneId, int? limit, AdminMasterService admin, CancellationToken ct) =>
    Results.Ok(await admin.GetActiveWristbandsWithLocationAsync(zoneId, limit ?? 100, ct))).RequireAuthorization("CommandAccess");

app.MapGet("/api/command/search", async (string q, ClaimsPrincipal user, AdminMasterService admin, CancellationToken ct) =>
{
    var actor = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "COMMAND_CONTROL_USER";
    return Results.Ok(await admin.SearchVisitorsAsync(q, actor, ct));
}).RequireAuthorization("CommandAccess");

app.MapGet("/api/command/history/{tid}", async (string tid, int? limit, AdminMasterService admin, CancellationToken ct) =>
    Results.Ok(await admin.GetMovementHistoryAsync(tid, limit ?? 50, ct))).RequireAuthorization("CommandAccess");

app.MapPost("/api/command/zones/{zoneId}/entry-control", async (
    string zoneId,
    ZoneEntryControlRequest req,
    RfidEdgeIngestionService ingestion,
    CancellationToken ct) =>
{
    var updated = await ingestion.SetZoneEntryControlAsync(zoneId, req.StopEntry, req.Reason, ct);
    return updated is null ? Results.NotFound(new { error = $"Zone '{zoneId}' not found." }) : Results.Ok(updated);
}).RequireAuthorization("CommandAccess");

// ---------- Admin Master Configuration, Staff Users & Oversight ----------
app.MapGet("/api/admin/zones", async (AdminMasterService admin, CancellationToken ct) =>
    Results.Ok(await admin.ListZonesAsync(ct))).RequireAuthorization("AdminDpoAccess");

app.MapPost("/api/admin/zones", async (VenueZone zone, AdminMasterService admin, CancellationToken ct) =>
    Results.Ok(await admin.UpsertZoneAsync(zone, ct))).RequireAuthorization("AdminDpoAccess");

app.MapDelete("/api/admin/zones/{zoneId}", async (string zoneId, AdminMasterService admin, CancellationToken ct) =>
{
    var ok = await admin.DeleteZoneAsync(zoneId, ct);
    return ok ? Results.Ok(new { deleted = zoneId }) : Results.NotFound(new { error = "Zone not found." });
}).RequireAuthorization("AdminDpoAccess");

app.MapGet("/api/admin/gates", async (AdminMasterService admin, CancellationToken ct) =>
    Results.Ok(await admin.ListGatesAsync(ct))).RequireAuthorization("AdminDpoAccess");

app.MapPost("/api/admin/gates", async (RfidGate gate, AdminMasterService admin, CancellationToken ct) =>
    Results.Ok(await admin.UpsertGateAsync(gate, ct))).RequireAuthorization("AdminDpoAccess");

app.MapDelete("/api/admin/gates/{gateId}", async (string gateId, AdminMasterService admin, CancellationToken ct) =>
{
    var ok = await admin.DeleteGateAsync(gateId, ct);
    return ok ? Results.Ok(new { deleted = gateId }) : Results.NotFound(new { error = "RFID Gate not found." });
}).RequireAuthorization("AdminDpoAccess");

app.MapGet("/api/admin/slots", async (AdminMasterService admin, CancellationToken ct) =>
    Results.Ok(await admin.ListAllSlotsAsync(ct))).RequireAuthorization("AdminDpoAccess");

app.MapPost("/api/admin/slots", async (AdminSlotRequest req, AdminMasterService admin, CancellationToken ct) =>
    Results.Ok(await admin.UpsertSlotAsync(req.SlotId, DateOnly.Parse(req.VisitDate), req.WindowLabel, req.GateCode, req.TotalCapacity, ct))).RequireAuthorization("AdminDpoAccess");

app.MapDelete("/api/admin/slots/{slotId}", async (string slotId, AdminMasterService admin, CancellationToken ct) =>
{
    var (ok, err) = await admin.DeleteSlotAsync(slotId, ct);
    return ok ? Results.Ok(new { deleted = slotId }) : Results.BadRequest(new { error = err });
}).RequireAuthorization("AdminDpoAccess");

app.MapPost("/api/admin/wristbands/batch", async (AdminBatchRequest req, AdminMasterService admin, CancellationToken ct) =>
{
    var added = await admin.ProvisionWristbandBatchAsync(req.BatchId, req.Count, req.HardwareType ?? "UHF-Gen2v2+NFC-Dual", req.WaterproofRating ?? "IP68-Waterproof", ct);
    return Results.Ok(new { added });
}).RequireAuthorization("AdminDpoAccess");

app.MapGet("/api/admin/events", async (AdminMasterService admin, CancellationToken ct) =>
    Results.Ok(await admin.ListEventsAsync(ct))).RequireAuthorization("AdminDpoAccess");

app.MapPost("/api/admin/events", async (AdminEventRequest req, AdminMasterService admin, CancellationToken ct) =>
{
    var ev = new EventMaster(
        req.EventId ?? string.Empty,
        req.Title,
        req.Description,
        req.EventDates,
        req.VenueName,
        req.VenueAddress,
        req.VenueSize,
        req.VenueHighlights,
        req.ExpectedFootfall,
        req.FloorPlanNotes,
        req.FloorPlanImageUrl,
        req.IsActive,
        DateTimeOffset.UtcNow,
        req.EventArea1Name ?? "Main Stage & Keynote Arena",
        req.EventArea2Name ?? "Tech Pods & Innovation Hub",
        req.EventArea3Name ?? "Cultural & Networking Arena",
        req.FoodCounter1Name ?? "North Refreshment & Water Court",
        req.FoodCounter2Name ?? "Central Dining & Beverage Plaza",
        req.FoodCounter3Name ?? "South Food & Rest Court");
    return Results.Ok(await admin.UpsertEventAsync(ev, ct));
}).RequireAuthorization("AdminDpoAccess");

app.MapPost("/api/admin/events/{eventId}/activate", async (string eventId, AdminMasterService admin, CancellationToken ct) =>
{
    var ok = await admin.ActivateEventAsync(eventId, ct);
    return ok ? Results.Ok(new { activated = eventId }) : Results.NotFound(new { error = "Event not found." });
}).RequireAuthorization("AdminDpoAccess");

app.MapDelete("/api/admin/events/{eventId}", async (string eventId, AdminMasterService admin, CancellationToken ct) =>
{
    var (ok, err) = await admin.DeleteEventAsync(eventId, ct);
    return ok ? Results.Ok(new { deleted = eventId }) : Results.BadRequest(new { error = err });
}).RequireAuthorization("AdminDpoAccess");

app.MapGet("/api/admin/users", async (StaffAuthService auth, CancellationToken ct) =>
    Results.Ok(await auth.ListUsersAsync(ct))).RequireAuthorization("AdminDpoAccess");

app.MapPost("/api/admin/users", async (CreateStaffUserRequest req, StaffAuthService auth, ClaimsPrincipal user, CancellationToken ct) =>
{
    var actor = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin";
    var (ok, created, err) = await auth.CreateUserAsync(req.LoginId, req.FullName, req.Role, req.Password, actor, ct);
    return ok ? Results.Ok(created) : Results.BadRequest(new { error = err });
}).RequireAuthorization("AdminDpoAccess");

app.MapPost("/api/admin/users/{loginId}/status", async (string loginId, UserStatusRequest req, StaffAuthService auth, ClaimsPrincipal user, CancellationToken ct) =>
{
    var actor = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin";
    var ok = await auth.SetUserActiveAsync(loginId, req.IsActive, actor, ct);
    return ok ? Results.Ok(new { loginId, req.IsActive }) : Results.BadRequest(new { error = "Cannot update user status." });
}).RequireAuthorization("AdminDpoAccess");

app.MapDelete("/api/admin/users/{loginId}", async (string loginId, StaffAuthService auth, ClaimsPrincipal user, CancellationToken ct) =>
{
    var actor = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin";
    var (ok, err) = await auth.DeleteUserAsync(loginId, actor, ct);
    return ok ? Results.Ok(new { deleted = loginId }) : Results.BadRequest(new { error = err });
}).RequireAuthorization("AdminDpoAccess");

// ---------- Movement Tracking, Hardware Adapter & Crowd Simulator ----------
app.MapGet("/api/tracking/zones", (RfidEdgeIngestionService ingestion) =>
    Results.Ok(new
    {
        zones = ingestion.GetLiveZoneSnapshots(),
        metrics = ingestion.GetIngestionMetrics(),
        adapterMode = ingestion.AdapterMode
    })).RequireAuthorization("CommandAccess");

app.MapGet("/api/tracking/gates", (RfidEdgeIngestionService ingestion) =>
    Results.Ok(ingestion.GetGates())).RequireAuthorization("CommandAccess");

app.MapGet("/api/tracking/stream", async (HttpContext ctx, RfidEdgeIngestionService ingestion, CancellationToken ct) =>
{
    ctx.Response.Headers.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    try
    {
        var jsonOptions = new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
        };
        while (!ct.IsCancellationRequested)
        {
            var payload = System.Text.Json.JsonSerializer.Serialize(
                ingestion.GetLiveZoneSnapshots(),
                jsonOptions);
            await ctx.Response.WriteAsync($"data: {payload}\n\n", ct);
            await ctx.Response.Body.FlushAsync(ct);
            await Task.Delay(1200, ct);
        }
    }
    catch (OperationCanceledException)
    {
        // Expected when the browser closes or refreshes the SSE stream
    }
}).RequireAuthorization("CommandAccess");

app.MapPost("/api/tracking/raw-reads", async (
    List<RawRfidRead> reads,
    RfidEdgeIngestionService ingestion,
    CancellationToken ct) =>
{
    var normalized = await ingestion.NormalizeRawReadsAsync(reads, ct);
    var (accepted, _) = await ingestion.IngestEventsAsync(normalized, bypassDedup: true, ct);
    var deduplicated = Math.Max(0, reads.Count - normalized.Count);
    return Results.Ok(new { received = reads.Count, accepted, deduplicated });
}).RequireAuthorization("CommandAccess");

app.MapPost("/api/simulator/burst", async (SimulatorBurstRequest? req, CrowdSimulatorService sim, CancellationToken ct) =>
{
    var result = await sim.RunBurstAsync(req?.EventCount ?? 5000, ct);
    return Results.Ok(result);
}).RequireAuthorization("CommandAccess");

app.MapPost("/api/simulator/stream", (SimulatorStreamRequest req, CrowdSimulatorService sim) =>
{
    sim.SetStreamState(req.Enabled, req.EventsPerSecond);
    return Results.Ok(new { streamRunning = sim.IsStreamRunning, eventsPerSecond = sim.EventsPerSecond });
}).RequireAuthorization("CommandAccess");

app.MapGet("/api/simulator/status", (CrowdSimulatorService sim) =>
    Results.Ok(new { streamRunning = sim.IsStreamRunning, eventsPerSecond = sim.EventsPerSecond })).RequireAuthorization("CommandAccess");

// ---------- Cumulative Reports ----------
app.MapGet("/api/reports/cumulative", async (CumulativeReportService reports, CancellationToken ct) =>
    Results.Ok(await reports.BuildCumulativeSummaryAsync(ct))).RequireAuthorization("CommandAccess");

app.MapGet("/api/reports/cumulative.csv", async (CumulativeReportService reports, CancellationToken ct) =>
{
    var csv = await reports.ExportCumulativeCsvAsync(ct);
    return Results.File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv", $"secms-cumulative-report-{DateTime.UtcNow:yyyyMMddHHmm}.csv");
}).RequireAuthorization("CommandAccess");

app.Run();

public partial class Program;

public sealed record LoginRequest(string LoginId, string Password);
public sealed record AdminEventRequest(
    string? EventId,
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
    string? EventArea1Name = null,
    string? EventArea2Name = null,
    string? EventArea3Name = null,
    string? FoodCounter1Name = null,
    string? FoodCounter2Name = null,
    string? FoodCounter3Name = null);
public sealed record PublicHistoryRequest(string MobileNumber, string Email, string CaptchaChallengeId, string CaptchaAnswer);
public sealed record CreateStaffUserRequest(string LoginId, string FullName, StaffRole Role, string? Password);
public sealed record UserStatusRequest(bool IsActive);

public sealed record SendOtpRequest(string Channel, string Destination);
public sealed record VerifyOtpRequest(string OtpToken, string Code, string Destination);
public sealed record VerifyIdPreviewRequest(IdentityType IdentityType, VerificationMethod VerificationMethod, string IdentifierOrPayload, string FullName, string? Metadata);

public sealed record RegisterAndBookRequest(
    IdentityType IdentityType,
    VerificationMethod VerificationMethod,
    string IdentifierOrPayload,
    string FullName,
    string? Gender,
    string PhoneNumber,
    string? Email,
    string? EmergencyContactName,
    string? EmergencyContactPhone,
    string? GroupId,
    string? GroupName,
    string? DateOfBirth,
    string? Metadata,
    string SlotId,
    bool ConsentAccepted,
    string? Language,
    IReadOnlyList<string>? GrantedPurposes,
    bool IsPublicSelfRegistration = false,
    string? CaptchaChallengeId = null,
    string? CaptchaAnswer = null,
    string? MobileOtpToken = null,
    string? EmailOtpToken = null,
    bool MobileVerifiedByOperator = false,
    string? BloodGroup = null,
    string? MedicalHistory = null);

public sealed record CounterRegisterAndIssueRequest(
    IdentityType IdentityType,
    VerificationMethod VerificationMethod,
    string IdentifierOrPayload,
    string FullName,
    string? Gender,
    string PhoneNumber,
    string? Email,
    string? EmergencyContactName,
    string? EmergencyContactPhone,
    string? GroupId,
    string? GroupName,
    string? DateOfBirth,
    string? Metadata,
    string SlotId,
    bool ConsentAccepted,
    string? Language,
    string? Tid,
    string? CounterId,
    string? BloodGroup = null,
    string? MedicalHistory = null);

public sealed record ZoneEntryControlRequest(bool StopEntry, string? Reason);
public sealed record AdminSlotRequest(string SlotId, string VisitDate, string WindowLabel, string GateCode, int TotalCapacity);
public sealed record AdminBatchRequest(string BatchId, int Count, string? HardwareType, string? WaterproofRating);

public sealed record QrVerifyRequest(string QrToken);
public sealed record IssueWristbandRequest(string QrToken, string? Tid, string? CounterId);
public sealed record SanitizeRequest(string? Tid);
public sealed record SimulatorBurstRequest(int EventCount);
public sealed record SimulatorStreamRequest(bool Enabled, int? EventsPerSecond);
public sealed record DsrSubmitRequest(string PersonTokenId, DsrRequestType RequestType, string? Details, string? NewPhone, string? NewEmail);
public sealed record PurgeRequest(string? PersonTokenId, string? Reason);
