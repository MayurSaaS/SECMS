using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SECMS.Domain;
using SECMS.Infrastructure.Identity;

namespace SECMS.Tests;

public sealed class SecmsEndToEndTests : IDisposable
{
    private readonly string _tempDir;
    private readonly WebApplicationFactory<Program> _factory;

    public SecmsEndToEndTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"secms-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Secms:PiiVaultDbPath"] = Path.Combine(_tempDir, "pii_vault.db"),
                        ["Secms:CoreAnalyticsDbPath"] = Path.Combine(_tempDir, "core_analytics.db"),
                        ["Secms:EdgeDedupCooldownSeconds"] = "8"
                    });
                });
            });
    }

    public void Dispose()
    {
        _factory.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task AadhaarVerifier_ValidatesVerhoeffAndOfflineXml_AndRejectsInvalid()
    {
        var opts = Options.Create(new SecmsOptions());
        var verifier = new AadhaarIdentityVerifier(opts);

        var valid = BuildValidVerhoeff("99994444555");
        var ok = await verifier.VerifyAsync(valid, "Aarav Sharma", null, VerificationMethod.AadhaarSandboxOtp);
        Assert.True(ok.IsValid);
        Assert.Equal(VisitorCategory.Domestic, ok.VisitorCategory);
        Assert.StartsWith("XXXX-XXXX-", ok.MaskedIdentifier);
        Assert.NotNull(ok.Steps);
        Assert.Equal(3, ok.Steps!.Count);

        var badLast = valid[^1] == '0' ? '1' : '0';
        var invalid = valid[..11] + badLast;
        var fail = await verifier.VerifyAsync(invalid, "Aarav Sharma", null, VerificationMethod.AadhaarSandboxOtp);
        Assert.False(fail.IsValid);

        var xml = """<OfflinePaperlessKyc referenceId="4821202612091234"><UidData><Poi name="Priya Nair"/></UidData></OfflinePaperlessKyc>""";
        var xmlRes = await verifier.VerifyAsync(xml, "Fallback", null, VerificationMethod.AadhaarOfflineXml);
        Assert.True(xmlRes.IsValid);
        Assert.Equal("Priya Nair", xmlRes.VerifiedDisplayName);
    }

    [Fact]
    public async Task NriPassportVerifier_ValidatesIcao9303Mrz_AndRejectsTamperedCheckDigit()
    {
        var verifier = new NriPassportIdentityVerifier(Options.Create(new SecmsOptions()));
        const string validMrz = "P<USADOE<<JOHN<<<<<<<<<<<<<<<<<<<<<<<<<<<<<<\nL898902C36USA6908061M9406236ZE184226B<<<<<14";

        var ok = await verifier.VerifyAsync(validMrz, "Fallback", null, VerificationMethod.PassportMrzOcr);
        Assert.True(ok.IsValid);
        Assert.Equal(VisitorCategory.Nri, ok.VisitorCategory);
        Assert.Equal("USA", ok.CountryCode);
        Assert.Equal("JOHN DOE", ok.VerifiedDisplayName);

        const string badMrz = "P<USADOE<<JOHN<<<<<<<<<<<<<<<<<<<<<<<<<<<<<<\nL898902C39USA6908061M9406236ZE184226B<<<<<14";
        var bad = await verifier.VerifyAsync(badMrz, "Fallback", null, VerificationMethod.PassportMrzOcr);
        Assert.False(bad.IsValid);
    }

    [Fact]
    public async Task PublicRegistration_RequiresCaptchaAndCurrentMobileEmailOtp_AndShowsVerificationSteps()
    {
        using var client = _factory.CreateClient();
        var slotsJson = JsonDocument.Parse(await client.GetStringAsync("/api/slots")).RootElement;
        var slotId = slotsJson[0].GetProperty("slotId").GetString()!;
        var validUid = BuildValidVerhoeff("77776666555");

        // 1. Live ID preview shows verification steps
        var previewResp = await client.PostAsJsonAsync("/api/public/verify-id-preview", new
        {
            identityType = 0,
            verificationMethod = 1,
            identifierOrPayload = validUid,
            fullName = "Kavya Rao",
            metadata = "IND"
        });
        previewResp.EnsureSuccessStatusCode();
        var previewJson = JsonDocument.Parse(await previewResp.Content.ReadAsStringAsync()).RootElement;
        Assert.True(previewJson.GetProperty("isValid").GetBoolean());
        Assert.Equal(3, previewJson.GetProperty("steps").GetArrayLength());

        // 2. Reject public self-reg without CAPTCHA / OTP
        var unverifiedResp = await client.PostAsJsonAsync("/api/register-and-book", new
        {
            identityType = 0,
            verificationMethod = 1,
            identifierOrPayload = validUid,
            fullName = "Kavya Rao",
            gender = "Female",
            phoneNumber = "+91-9899001122",
            email = "kavya@example.in",
            emergencyContactName = "Rohan Rao",
            emergencyContactPhone = "+91-9899001199",
            bloodGroup = "O+",
            medicalHistory = "Mild asthma - carries inhaler",
            groupName = "Rao Family",
            slotId,
            consentAccepted = true,
            language = "en",
            isPublicSelfRegistration = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, unverifiedResp.StatusCode);

        // 3. Complete Mobile OTP, Email OTP, and CAPTCHA
        var mOtpSend = await (await client.PostAsJsonAsync("/api/public/send-otp", new { channel = "Mobile", destination = "+91-9899001122" })).Content.ReadFromJsonAsync<JsonElement>();
        var mToken = mOtpSend.GetProperty("otpToken").GetString()!;
        var mCode = mOtpSend.GetProperty("sandboxOtpPreview").GetString()!;
        (await client.PostAsJsonAsync("/api/public/verify-otp", new { otpToken = mToken, code = mCode, destination = "+91-9899001122" })).EnsureSuccessStatusCode();

        var eOtpSend = await (await client.PostAsJsonAsync("/api/public/send-otp", new { channel = "Email", destination = "kavya@example.in" })).Content.ReadFromJsonAsync<JsonElement>();
        var eToken = eOtpSend.GetProperty("otpToken").GetString()!;
        var eCode = eOtpSend.GetProperty("sandboxOtpPreview").GetString()!;
        (await client.PostAsJsonAsync("/api/public/verify-otp", new { otpToken = eToken, code = eCode, destination = "kavya@example.in" })).EnsureSuccessStatusCode();

        // Extract CAPTCHA text from generated SVG for test verification
        var capJson = JsonDocument.Parse(await client.GetStringAsync("/api/public/captcha")).RootElement;
        var capId = capJson.GetProperty("challengeId").GetString()!;
        var capSvg = capJson.GetProperty("svg").GetString()!;
        var startIdx = capSvg.IndexOf('>', capSvg.IndexOf("<text", StringComparison.Ordinal)) + 1;
        var endIdx = capSvg.IndexOf("</text>", StringComparison.Ordinal);
        var capCode = capSvg[startIdx..endIdx].Trim();

        var pubReg = await client.PostAsJsonAsync("/api/register-and-book", new
        {
            identityType = 0,
            verificationMethod = 1,
            identifierOrPayload = validUid,
            fullName = "Kavya Rao",
            gender = "Female",
            phoneNumber = "+91-9899001122",
            email = "kavya@example.in",
            emergencyContactName = "Rohan Rao",
            emergencyContactPhone = "+91-9899001199",
            bloodGroup = "O+",
            medicalHistory = "Mild asthma - carries inhaler",
            groupName = "Rao Family",
            slotId,
            consentAccepted = true,
            language = "en",
            isPublicSelfRegistration = true,
            captchaChallengeId = capId,
            captchaAnswer = capCode,
            mobileOtpToken = mToken,
            emailOtpToken = eToken
        });
        pubReg.EnsureSuccessStatusCode();
        var regOut = JsonDocument.Parse(await pubReg.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Female", regOut.GetProperty("gender").GetString());
        Assert.Equal("Rohan Rao", regOut.GetProperty("emergencyContactName").GetString());
        Assert.Equal("O+", regOut.GetProperty("bloodGroup").GetString());
        Assert.Equal("Mild asthma - carries inhaler", regOut.GetProperty("medicalHistory").GetString());
        Assert.StartsWith("GRP-", regOut.GetProperty("groupId").GetString());
    }

    [Fact]
    public async Task Auth_RedirectsUnauthenticatedToLogin_EnforcesRbac_AndSupportsUserManagement()
    {
        using var anonClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // 1. Default public home (/ and /index.html), /login.html, and /register.html open without login
        Assert.Equal(HttpStatusCode.OK, (await anonClient.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonClient.GetAsync("/index.html")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonClient.GetAsync("/login.html")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonClient.GetAsync("/register.html")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonClient.GetAsync("/my-history.html")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonClient.GetAsync("/api/public/overview")).StatusCode);

        // 2. Protected staff portal (/staff.html) redirects to /login.html when unauthenticated
        var staffResp = await anonClient.GetAsync("/staff.html");
        Assert.Equal(HttpStatusCode.Redirect, staffResp.StatusCode);
        Assert.Equal("/login.html", staffResp.Headers.Location?.OriginalString);

        // 3. Unauthenticated protected API calls return 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/admin/zones")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/command/search?q=test")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/dpdp/vault")).StatusCode);

        // 4. Wrong password fails with 401
        var badLogin = await anonClient.PostAsJsonAsync("/api/auth/login", new { loginId = "admin", password = "WrongPassword!" });
        Assert.Equal(HttpStatusCode.Unauthorized, badLogin.StatusCode);

        // 5. Counter user can access Counter APIs but gets 403 on Admin APIs
        using var counterClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var counterLogin = await counterClient.PostAsJsonAsync("/api/auth/login", new { loginId = "counter01", password = "Counter@2026" });
        counterLogin.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await counterClient.GetAsync("/staff.html")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await counterClient.GetAsync("/api/bookings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await counterClient.GetAsync("/api/admin/zones")).StatusCode);

        // 6. Admin creates a new user & logs in with those credentials, then logs out
        using var adminClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        (await adminClient.PostAsJsonAsync("/api/auth/login", new { loginId = "admin", password = "Admin@2026" })).EnsureSuccessStatusCode();

        var createUser = await adminClient.PostAsJsonAsync("/api/admin/users", new
        {
            loginId = "cmd_ops_02",
            fullName = "Command Officer 02",
            role = 1, // CommandCenter
            password = "CmdUser@2026"
        });
        createUser.EnsureSuccessStatusCode();

        using var newUserClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        (await newUserClient.PostAsJsonAsync("/api/auth/login", new { loginId = "cmd_ops_02", password = "CmdUser@2026" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await newUserClient.GetAsync("/api/reports/cumulative")).StatusCode);

        // Logout clears session & redirects back to login
        (await newUserClient.PostAsync("/api/auth/logout", null)).EnsureSuccessStatusCode();
        var afterLogout = await newUserClient.GetAsync("/staff.html");
        Assert.Equal(HttpStatusCode.Redirect, afterLogout.StatusCode);
        Assert.Equal("/login.html", afterLogout.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task PublicHistory_RequiresCaptchaAndMatchingMobileEmail_AndReturnsFullLifecycleTimeline()
    {
        using var pubClient = _factory.CreateClient();
        using var adminClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        (await adminClient.PostAsJsonAsync("/api/auth/login", new { loginId = "admin", password = "Admin@2026" })).EnsureSuccessStatusCode();

        // 1. Register visitor via public portal
        var slotsJson = JsonDocument.Parse(await pubClient.GetStringAsync("/api/slots")).RootElement;
        var slotId = slotsJson[0].GetProperty("slotId").GetString()!;
        var validUid = BuildValidVerhoeff("66665555444");
        const string mobile = "+91-9812345678";
        const string email = "vikram.patel@example.in";

        var mOtp = await (await pubClient.PostAsJsonAsync("/api/public/send-otp", new { channel = "Mobile", destination = mobile })).Content.ReadFromJsonAsync<JsonElement>();
        (await pubClient.PostAsJsonAsync("/api/public/verify-otp", new { otpToken = mOtp.GetProperty("otpToken").GetString(), code = mOtp.GetProperty("sandboxOtpPreview").GetString(), destination = mobile })).EnsureSuccessStatusCode();

        var eOtp = await (await pubClient.PostAsJsonAsync("/api/public/send-otp", new { channel = "Email", destination = email })).Content.ReadFromJsonAsync<JsonElement>();
        (await pubClient.PostAsJsonAsync("/api/public/verify-otp", new { otpToken = eOtp.GetProperty("otpToken").GetString(), code = eOtp.GetProperty("sandboxOtpPreview").GetString(), destination = email })).EnsureSuccessStatusCode();

        var regCap = await ReadCaptchaFromApiAsync(pubClient);
        var regResp = await pubClient.PostAsJsonAsync("/api/register-and-book", new
        {
            identityType = 0,
            verificationMethod = 1,
            identifierOrPayload = validUid,
            fullName = "Vikram Patel",
            gender = "Male",
            phoneNumber = mobile,
            email,
            emergencyContactName = "Neha Patel",
            emergencyContactPhone = "+91-9812345600",
            groupName = "Patel Family",
            slotId,
            consentAccepted = true,
            language = "en",
            isPublicSelfRegistration = true,
            captchaChallengeId = regCap.Id,
            captchaAnswer = regCap.Code,
            mobileOtpToken = mOtp.GetProperty("otpToken").GetString(),
            emailOtpToken = eOtp.GetProperty("otpToken").GetString()
        });
        regResp.EnsureSuccessStatusCode();
        var qrToken = JsonDocument.Parse(await regResp.Content.ReadAsStringAsync()).RootElement.GetProperty("booking").GetProperty("signedQrToken").GetString()!;

        // 2. Counter issues waterproof RFID wristband
        var issueResp = await adminClient.PostAsJsonAsync("/api/wristbands/issue", new { qrToken, tid = "AUTO", counterId = "COUNTER-02" });
        issueResp.EnsureSuccessStatusCode();
        var tid = JsonDocument.Parse(await issueResp.Content.ReadAsStringAsync()).RootElement.GetProperty("wristband").GetProperty("tid").GetString()!;

        // 3. Visitor passes through entry gate, then returns wristband
        (await adminClient.PostAsJsonAsync("/api/tracking/raw-reads", new[]
        {
            new { gateId = "G-ENTRY-01", tid, rssiDbm = -48, observedAtUtc = DateTimeOffset.UtcNow, protocol = "LLRP-UHF-Gen2" }
        })).EnsureSuccessStatusCode();
        await Task.Delay(500);
        (await adminClient.PostAsync($"/api/wristbands/{Uri.EscapeDataString(tid)}/return", null)).EnsureSuccessStatusCode();

        // 4. Reject history lookup with wrong CAPTCHA or mismatched email
        var badCapResp = await pubClient.PostAsJsonAsync("/api/public/my-history", new { mobileNumber = mobile, email, captchaChallengeId = "invalid", captchaAnswer = "WRONG" });
        Assert.Equal(HttpStatusCode.BadRequest, badCapResp.StatusCode);

        var cap1 = await ReadCaptchaFromApiAsync(pubClient);
        var mismatchResp = await pubClient.PostAsJsonAsync("/api/public/my-history", new { mobileNumber = mobile, email = "other@example.in", captchaChallengeId = cap1.Id, captchaAnswer = cap1.Code });
        Assert.Equal(HttpStatusCode.NotFound, mismatchResp.StatusCode);

        // 5. Valid Mobile + Email + CAPTCHA returns complete chronological activity log
        var cap2 = await ReadCaptchaFromApiAsync(pubClient);
        var histResp = await pubClient.PostAsJsonAsync("/api/public/my-history", new { mobileNumber = mobile, email, captchaChallengeId = cap2.Id, captchaAnswer = cap2.Code });
        histResp.EnsureSuccessStatusCode();
        var histJson = JsonDocument.Parse(await histResp.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, histJson.GetProperty("count").GetInt32());

        var activities = histJson.GetProperty("profiles")[0].GetProperty("timeline")
            .EnumerateArray()
            .Select(x => x.GetProperty("activityType").GetString()!)
            .ToList();

        Assert.Contains("REGISTRATION", activities);
        Assert.Contains("DPDP_CONSENT", activities);
        Assert.Contains("SLOT_BOOKING", activities);
        Assert.Contains("RFID_ISSUED", activities);
        Assert.Contains("GATE_MOVEMENT", activities);
        Assert.Contains("RFID_RETURNED", activities);
    }

    private static async Task<(string Id, string Code)> ReadCaptchaFromApiAsync(HttpClient client)
    {
        var capJson = JsonDocument.Parse(await client.GetStringAsync("/api/public/captcha")).RootElement;
        var capId = capJson.GetProperty("challengeId").GetString()!;
        var capSvg = capJson.GetProperty("svg").GetString()!;
        var startIdx = capSvg.IndexOf('>', capSvg.IndexOf("<text", StringComparison.Ordinal)) + 1;
        var endIdx = capSvg.IndexOf("</text>", StringComparison.Ordinal);
        return (capId, capSvg[startIdx..endIdx].Trim());
    }

    [Fact]
    public async Task EndToEnd_CounterWalkIn_CommandSearch_ZoneStopEntry_AdminMasters_And_DpdpPurge()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        (await client.PostAsJsonAsync("/api/auth/login", new { loginId = "admin", password = "Admin@2026" })).EnsureSuccessStatusCode();

        var slotsJson = JsonDocument.Parse(await client.GetStringAsync("/api/slots")).RootElement;
        var slotId = slotsJson[0].GetProperty("slotId").GetString()!;
        var validUid = BuildValidVerhoeff("88887777666");

        // 1. Authorised Counter User registers walk-in & issues RFID wristband immediately
        var counterIssue = await client.PostAsJsonAsync("/api/counter/register-and-issue", new
        {
            identityType = 0,
            verificationMethod = 1,
            identifierOrPayload = validUid,
            fullName = "Meera Iyer",
            gender = "Female",
            phoneNumber = "+91-9811112222",
            emergencyContactName = "Suresh Iyer",
            emergencyContactPhone = "+91-9811113333",
            bloodGroup = "B+",
            medicalHistory = "Type-2 Diabetes",
            groupName = "Iyer Group",
            slotId,
            consentAccepted = true,
            language = "en",
            tid = "AUTO",
            counterId = "COUNTER-01"
        });
        counterIssue.EnsureSuccessStatusCode();
        var ciJson = JsonDocument.Parse(await counterIssue.Content.ReadAsStringAsync()).RootElement;
        var personToken = ciJson.GetProperty("personTokenId").GetString()!;
        var tid = ciJson.GetProperty("wristband").GetProperty("tid").GetString()!;
        var bookingId = ciJson.GetProperty("booking").GetProperty("bookingId").GetString()!;

        // 2. Duplicate raw RF reads -> Edge deduplication drops 2nd read within cooldown
        var now = DateTimeOffset.UtcNow;
        var rawResp = await client.PostAsJsonAsync("/api/tracking/raw-reads", new[]
        {
            new { gateId = "G-ENTRY-01", tid, rssiDbm = -49, observedAtUtc = now, protocol = "LLRP-UHF-Gen2" },
            new { gateId = "G-ENTRY-01", tid, rssiDbm = -51, observedAtUtc = now.AddSeconds(2), protocol = "LLRP-UHF-Gen2" }
        });
        rawResp.EnsureSuccessStatusCode();
        var rawJson = JsonDocument.Parse(await rawResp.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, rawJson.GetProperty("accepted").GetInt32());
        Assert.Equal(1, rawJson.GetProperty("deduplicated").GetInt32());

        // 3. Command & Control: Stop Entry on Z-SANCTUM -> incoming G-SANCTUM-IN read is blocked!
        var holdResp = await client.PostAsJsonAsync("/api/command/zones/Z-SANCTUM/entry-control", new { stopEntry = true, reason = "Near Capacity" });
        holdResp.EnsureSuccessStatusCode();

        var blockedRead = await client.PostAsJsonAsync("/api/tracking/raw-reads", new[]
        {
            new { gateId = "G-SANCTUM-IN", tid, rssiDbm = -45, observedAtUtc = now.AddSeconds(15), protocol = "LLRP-UHF-Gen2" }
        });
        blockedRead.EnsureSuccessStatusCode();
        Assert.Equal(0, JsonDocument.Parse(await blockedRead.Content.ReadAsStringAsync()).RootElement.GetProperty("accepted").GetInt32());

        // Resume Entry
        (await client.PostAsJsonAsync("/api/command/zones/Z-SANCTUM/entry-control", new { stopEntry = false })).EnsureSuccessStatusCode();

        await Task.Delay(600);

        // 4. Command & Control: Search Anyone + Active Wristbands + History
        var searchResp = await client.GetAsync("/api/command/search?q=Meera");
        searchResp.EnsureSuccessStatusCode();
        var searchArr = JsonDocument.Parse(await searchResp.Content.ReadAsStringAsync()).RootElement;
        Assert.True(searchArr.GetArrayLength() >= 1);
        Assert.Equal(bookingId, searchArr[0].GetProperty("bookingId").GetString());
        Assert.Equal("B+", searchArr[0].GetProperty("bloodGroup").GetString());
        Assert.Equal("Type-2 Diabetes", searchArr[0].GetProperty("medicalHistory").GetString());

        var activeResp = await client.GetAsync("/api/command/active-wristbands");
        activeResp.EnsureSuccessStatusCode();
        Assert.True(JsonDocument.Parse(await activeResp.Content.ReadAsStringAsync()).RootElement.GetArrayLength() >= 1);

        var histResp = await client.GetAsync($"/api/command/history/{Uri.EscapeDataString(tid)}");
        histResp.EnsureSuccessStatusCode();
        Assert.True(JsonDocument.Parse(await histResp.Content.ReadAsStringAsync()).RootElement.GetArrayLength() >= 1);

        // 5. Admin Master Configuration: update zone & provision wristband batch
        var adminZoneResp = await client.PostAsJsonAsync("/api/admin/zones", new
        {
            zoneId = "Z-VIP",
            name = "VIP Lounge",
            maxCapacity = 5000,
            warningThresholdPct = 70,
            criticalThresholdPct = 90,
            entryStopped = false
        });
        adminZoneResp.EnsureSuccessStatusCode();

        var batchResp = await client.PostAsJsonAsync("/api/admin/wristbands/batch", new { batchId = "BATCH-TEST", count = 5 });
        batchResp.EnsureSuccessStatusCode();
        Assert.Equal(5, JsonDocument.Parse(await batchResp.Content.ReadAsStringAsync()).RootElement.GetProperty("added").GetInt32());

        // 5b. Admin creates and activates a new Event with Venue & Floor Plan details -> visible in public overview
        var createEventResp = await client.PostAsJsonAsync("/api/admin/events", new
        {
            eventId = "EVT-2026-EXPO",
            title = "TECH CROWD EXPO 2026",
            description = "Mega expo showcasing smart crowd RFID.",
            eventDates = "20-21 Dec 2026",
            venueName = "GUCEC, Ahmedabad",
            venueAddress = "Vigyan Bhavan, Sci. City, Ahmedabad",
            venueSize = "3000+ Sq. Meter",
            venueHighlights = "60-acre premier hub with column-less halls.",
            expectedFootfall = "1.2 Crore / Day",
            floorPlanNotes = "Convention Hall + Food Court + RFID Entry",
            floorPlanImageUrl = (string?)null,
            isActive = true,
            eventArea1Name = "Keynote Dome",
            eventArea2Name = "AI Innovation Hall",
            eventArea3Name = "Smart City Arena",
            foodCounter1Name = "Gujarati Food Court",
            foodCounter2Name = "Beverage Hub",
            foodCounter3Name = "South Cafe Lounge"
        });
        createEventResp.EnsureSuccessStatusCode();

        var overviewJson = JsonDocument.Parse(await client.GetStringAsync("/api/public/overview")).RootElement;
        Assert.Equal("TECH CROWD EXPO 2026", overviewJson.GetProperty("activeEvent").GetProperty("title").GetString());
        Assert.Equal("GUCEC, Ahmedabad", overviewJson.GetProperty("activeEvent").GetProperty("venueName").GetString());
        Assert.Equal("3000+ Sq. Meter", overviewJson.GetProperty("activeEvent").GetProperty("venueSize").GetString());
        Assert.Equal("Keynote Dome", overviewJson.GetProperty("activeEvent").GetProperty("eventArea1Name").GetString());
        Assert.Equal("Gujarati Food Court", overviewJson.GetProperty("activeEvent").GetProperty("foodCounter1Name").GetString());

        // 6. Return & Sanitize waterproof wristband for reuse
        (await client.PostAsync($"/api/wristbands/{Uri.EscapeDataString(tid)}/return", null)).EnsureSuccessStatusCode();
        var sanResp = await client.PostAsJsonAsync("/api/wristbands/sanitize", new { tid });
        sanResp.EnsureSuccessStatusCode();
        Assert.Equal(1, JsonDocument.Parse(await sanResp.Content.ReadAsStringAsync()).RootElement.GetProperty("sanitizedAndReprovisioned").GetInt32());

        // 7. DPDP Layman Notice + Erasure
        var noticeJson = JsonDocument.Parse(await client.GetStringAsync("/api/dpdp/notice?lang=en")).RootElement;
        Assert.True(noticeJson.GetProperty("laymanHighlights").GetArrayLength() >= 3);

        var eraseResp = await client.PostAsJsonAsync("/api/dpdp/dsr", new
        {
            personTokenId = personToken,
            requestType = 2,
            details = "Post-visit erasure"
        });
        eraseResp.EnsureSuccessStatusCode();

        var vaultArr = JsonDocument.Parse(await client.GetStringAsync("/api/dpdp/vault")).RootElement;
        var record = vaultArr.EnumerateArray().First(x => x.GetProperty("personTokenId").GetString() == personToken);
        Assert.True(record.GetProperty("isPurged").GetBoolean());
        Assert.Equal("PURGED", record.GetProperty("maskedIdentifier").GetString());

        // 8. Admin Master CRUD Lists + Delete (Zones, Gates, Slots, Events, Users)
        var gatesArr = JsonDocument.Parse(await client.GetStringAsync("/api/admin/gates")).RootElement;
        Assert.True(gatesArr.GetArrayLength() > 0);
        var slotsArr = JsonDocument.Parse(await client.GetStringAsync("/api/admin/slots")).RootElement;
        Assert.True(slotsArr.GetArrayLength() > 0);

        (await client.PostAsJsonAsync("/api/admin/zones", new
        {
            zoneId = "Z-TMP-DEL",
            name = "Temp Delete Zone",
            maxCapacity = 500,
            warningThresholdPct = 70,
            criticalThresholdPct = 90,
            entryStopped = false
        })).EnsureSuccessStatusCode();
        (await client.DeleteAsync("/api/admin/zones/Z-TMP-DEL")).EnsureSuccessStatusCode();

        (await client.PostAsJsonAsync("/api/admin/gates", new
        {
            gateId = "G-TMP-DEL",
            zoneId = "Z-SANCTUM",
            name = "Temp Delete Gate",
            defaultDirection = 0,
            readerProtocol = "LLRP-UHF-Gen2"
        })).EnsureSuccessStatusCode();
        (await client.DeleteAsync("/api/admin/gates/G-TMP-DEL")).EnsureSuccessStatusCode();

        (await client.PostAsJsonAsync("/api/admin/slots", new
        {
            slotId = "SLOT-TMP-DEL",
            visitDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"),
            windowLabel = "22:00 - 23:00",
            gateCode = "GATE-A",
            totalCapacity = 100
        })).EnsureSuccessStatusCode();
        (await client.DeleteAsync("/api/admin/slots/SLOT-TMP-DEL")).EnsureSuccessStatusCode();

        (await client.PostAsJsonAsync("/api/admin/events", new
        {
            eventId = "EVT-TMP-DEL",
            title = "Temp Inactive Event",
            description = "Delete test",
            eventDates = "25 Dec 2026",
            venueName = "Temp Venue",
            venueAddress = "Temp Address",
            venueSize = "1000 Sq. Meter",
            venueHighlights = "Highlights",
            expectedFootfall = "1000",
            floorPlanNotes = "Notes",
            isActive = false
        })).EnsureSuccessStatusCode();
        (await client.DeleteAsync("/api/admin/events/EVT-TMP-DEL")).EnsureSuccessStatusCode();

        (await client.PostAsJsonAsync("/api/admin/users", new
        {
            loginId = "tmp_del_user",
            fullName = "Temp User",
            role = 0,
            password = "TempUser@2026"
        })).EnsureSuccessStatusCode();
        // Edit without changing password
        (await client.PostAsJsonAsync("/api/admin/users", new
        {
            loginId = "tmp_del_user",
            fullName = "Temp User Edited",
            role = 1,
            password = ""
        })).EnsureSuccessStatusCode();
        (await client.DeleteAsync("/api/admin/users/tmp_del_user")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync("/api/admin/users/admin")).StatusCode);
    }

    private static string BuildValidVerhoeff(string prefix11)
    {
        int[,] d =
        {
            {0,1,2,3,4,5,6,7,8,9},{1,2,3,4,0,6,7,8,9,5},{2,3,4,0,1,7,8,9,5,6},{3,4,0,1,2,8,9,5,6,7},{4,0,1,2,3,9,5,6,7,8},
            {5,9,8,7,6,0,4,3,2,1},{6,5,9,8,7,1,0,4,3,2},{7,6,5,9,8,2,1,0,4,3},{8,7,6,5,9,3,2,1,0,4},{9,8,7,6,5,4,3,2,1,0}
        };
        int[,] p =
        {
            {0,1,2,3,4,5,6,7,8,9},{1,5,7,6,2,8,3,0,9,4},{5,8,0,3,7,9,6,1,4,2},{8,9,1,6,0,4,3,5,2,7},
            {9,4,5,3,1,2,6,8,7,0},{4,2,8,6,5,7,3,9,0,1},{2,7,9,3,8,0,6,4,1,5},{7,0,4,6,9,1,3,2,5,8}
        };
        int[] inv = [0, 4, 3, 2, 1, 5, 6, 7, 8, 9];

        var c = 0;
        var reversed = prefix11.Reverse().ToArray();
        for (var i = 0; i < reversed.Length; i++)
        {
            c = d[c, p[(i + 1) % 8, reversed[i] - '0']];
        }
        return prefix11 + inv[c];
    }
}
