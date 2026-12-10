using System.Collections.Concurrent;
using System.Security;
using System.Security.Cryptography;
using SECMS.Domain;

namespace SECMS.Infrastructure.Security;

public sealed class PublicCaptchaService : ICaptchaService
{
    private readonly ConcurrentDictionary<string, (string Answer, DateTimeOffset ExpiresAt)> _challenges = new();

    public (string ChallengeId, string SvgMarkup, string PromptHint) GenerateChallenge()
    {
        CleanupExpired();
        var a = RandomNumberGenerator.GetInt32(10, 49);
        var b = RandomNumberGenerator.GetInt32(1, 9);
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var code = new string(Enumerable.Range(0, 5).Select(_ => chars[RandomNumberGenerator.GetInt32(chars.Length)]).ToArray());

        // Use crisp 5-char visual code SVG
        var challengeId = $"CAP-{Guid.NewGuid():N}"[..16];
        _challenges[challengeId] = (code, DateTimeOffset.UtcNow.AddMinutes(5));

        var escaped = SecurityElement.Escape(code);
        var svg = $"""
            <svg xmlns="http://www.w3.org/2000/svg" width="170" height="48" viewBox="0 0 170 48">
              <rect width="170" height="48" rx="8" fill="#eff6ff" stroke="#bfdbfe"/>
              <line x1="8" y1="{a % 38 + 5}" x2="162" y2="{(a + b) % 38 + 5}" stroke="#93c5fd" stroke-width="1.5"/>
              <line x1="12" y1="36" x2="155" y2="12" stroke="#cbd5e1" stroke-width="1.2"/>
              <text x="20" y="33" font-family="Consolas, monospace" font-size="24" font-weight="700" letter-spacing="5" fill="#1e3a8a">{escaped}</text>
            </svg>
            """;

        return (challengeId, svg, $"Enter the 5 characters shown ({a - a + 5} chars, case-insensitive)");
    }

    public bool ValidateAndConsume(string challengeId, string userAnswer)
    {
        if (string.IsNullOrWhiteSpace(challengeId) || string.IsNullOrWhiteSpace(userAnswer))
        {
            return false;
        }

        if (!_challenges.TryRemove(challengeId.Trim(), out var entry))
        {
            return false;
        }

        if (DateTimeOffset.UtcNow > entry.ExpiresAt)
        {
            return false;
        }

        return string.Equals(entry.Answer, userAnswer.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private void CleanupExpired()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kv in _challenges)
        {
            if (kv.Value.ExpiresAt < now)
            {
                _challenges.TryRemove(kv.Key, out _);
            }
        }
    }
}

public sealed class OtpVerificationService : IOtpVerificationService
{
    private readonly ConcurrentDictionary<string, (string Channel, string Destination, string Code, DateTimeOffset ExpiresAt, bool Verified)> _otps = new();

    public (string OtpToken, string SandboxPreviewCode) IssueOtp(string channel, string destination)
    {
        var code = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
        var token = $"OTP-{Guid.NewGuid():N}"[..18];
        _otps[token] = (channel.Trim(), destination.Trim().ToLowerInvariant(), code, DateTimeOffset.UtcNow.AddMinutes(10), false);
        return (token, code);
    }

    public bool VerifyOtp(string otpToken, string code, string expectedDestination)
    {
        if (string.IsNullOrWhiteSpace(otpToken) || string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(expectedDestination))
        {
            return false;
        }

        if (!_otps.TryGetValue(otpToken.Trim(), out var entry))
        {
            return false;
        }

        if (DateTimeOffset.UtcNow > entry.ExpiresAt)
        {
            return false;
        }

        var matches = string.Equals(entry.Code, code.Trim(), StringComparison.Ordinal)
                      && string.Equals(entry.Destination, expectedDestination.Trim().ToLowerInvariant(), StringComparison.OrdinalIgnoreCase);

        if (matches)
        {
            _otps[otpToken.Trim()] = entry with { Verified = true };
        }

        return matches;
    }

    public bool IsTokenVerifiedFor(string otpToken, string expectedDestination)
    {
        if (string.IsNullOrWhiteSpace(otpToken) || string.IsNullOrWhiteSpace(expectedDestination))
        {
            return false;
        }

        return _otps.TryGetValue(otpToken.Trim(), out var entry)
               && entry.Verified
               && DateTimeOffset.UtcNow <= entry.ExpiresAt
               && string.Equals(entry.Destination, expectedDestination.Trim().ToLowerInvariant(), StringComparison.OrdinalIgnoreCase);
    }
}
