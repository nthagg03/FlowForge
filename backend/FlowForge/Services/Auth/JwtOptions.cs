using System.Text;

namespace FlowForge.Services.Auth;

public class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "FlowForge";
    public string Audience { get; set; } = "FlowForge";
    public string Key { get; set; } = string.Empty;
    public int ExpirationMinutes { get; set; } = 15;
    public int RefreshTokenExpirationDays { get; set; } = 7;
    public bool? RefreshCookieSecure { get; set; }

    public static void ValidateKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || Encoding.UTF8.GetByteCount(key) < 32)
        {
            throw new InvalidOperationException(
                "Jwt:Key must be configured (via user-secrets or environment variables) and be at least 32 bytes.");
        }

        if (key.Trim().StartsWith("ChangeMe", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Jwt:Key must not use a placeholder value starting with 'ChangeMe'. Generate a strong random key (at least 32 bytes).");
        }
    }
}
