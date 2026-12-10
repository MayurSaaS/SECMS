using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using QRCoder;
using SECMS.Domain;

namespace SECMS.Infrastructure.Qr;

public sealed class SignedQrTokenService : IQrTokenService
{
    private readonly byte[] _hmacKey;

    public SignedQrTokenService(IOptions<SecmsOptions> options)
    {
        _hmacKey = SHA256.HashData(Encoding.UTF8.GetBytes(options.Value.QrSigningSecret));
    }

    public (string Token, SignedQrPayload Payload) CreateSignedToken(BookingRecord draft, DateTimeOffset expiresAtUtc)
    {
        var issuedUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var expUnix = expiresAtUtc.ToUnixTimeSeconds();
        var prefix = draft.PersonTokenId.Length >= 6 ? draft.PersonTokenId[..6] : draft.PersonTokenId;

        var unsigned = new
        {
            jti = draft.QrJti,
            bid = draft.BookingId,
            sid = draft.SlotId,
            vdt = draft.VisitDate.ToString("yyyy-MM-dd"),
            gate = draft.GateCode,
            cat = draft.VisitorCategory.ToString(),
            ptp = prefix,
            iat = issuedUnix,
            exp = expUnix
        };

        var payloadJson = JsonSerializer.Serialize(unsigned);
        var payloadB64 = Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        var sigB64 = ComputeSignature(payloadB64);
        var token = $"SECMS1.{payloadB64}.{sigB64}";

        var payload = new SignedQrPayload(
            draft.QrJti,
            draft.BookingId,
            draft.SlotId,
            draft.VisitDate.ToString("yyyy-MM-dd"),
            draft.GateCode,
            draft.VisitorCategory.ToString(),
            prefix,
            issuedUnix,
            expUnix,
            sigB64);

        return (token, payload);
    }

    public bool TryValidateToken(string token, out SignedQrPayload? payload, out string? error)
    {
        payload = null;
        error = null;

        if (string.IsNullOrWhiteSpace(token))
        {
            error = "QR token is empty.";
            return false;
        }

        var parts = token.Trim().Split('.');
        if (parts.Length != 3 || parts[0] != "SECMS1")
        {
            error = "Invalid SECMS QR format.";
            return false;
        }

        var expectedSig = ComputeSignature(parts[1]);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expectedSig),
                Encoding.UTF8.GetBytes(parts[2])))
        {
            error = "QR cryptographic signature mismatch (tampered or forged QR).";
            return false;
        }

        try
        {
            var json = Encoding.UTF8.GetString(Base64UrlDecode(parts[1]));
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var exp = r.GetProperty("exp").GetInt64();
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp)
            {
                error = "QR pass has expired.";
                return false;
            }

            payload = new SignedQrPayload(
                r.GetProperty("jti").GetString()!,
                r.GetProperty("bid").GetString()!,
                r.GetProperty("sid").GetString()!,
                r.GetProperty("vdt").GetString()!,
                r.GetProperty("gate").GetString()!,
                r.GetProperty("cat").GetString()!,
                r.GetProperty("ptp").GetString()!,
                r.GetProperty("iat").GetInt64(),
                exp,
                parts[2]);

            return true;
        }
        catch (Exception ex)
        {
            error = $"Malformed QR payload: {ex.Message}";
            return false;
        }
    }

    public string RenderQrSvg(string token)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(token, QRCodeGenerator.ECCLevel.M);
        using var svg = new SvgQRCode(data);
        return svg.GetGraphic(5);
    }

    private string ComputeSignature(string payloadB64)
    {
        using var hmac = new HMACSHA256(_hmacKey);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payloadB64));
        return Base64UrlEncode(hash);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string input)
    {
        var padded = input.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }
        return Convert.FromBase64String(padded);
    }
}
