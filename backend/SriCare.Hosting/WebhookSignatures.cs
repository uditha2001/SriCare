using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace SriCare.Hosting;

public sealed class WebhookSignatures(IConfiguration configuration)
{
    public string Sign(ReadOnlySpan<byte> payload)
    {
        var secret = configuration["Security:WebhookKey"];
        if (secret is null || Encoding.UTF8.GetByteCount(secret) < 32)
            throw new InvalidOperationException("Configure Security:WebhookKey with at least 32 bytes.");
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload));
    }

    public bool Verify(ReadOnlySpan<byte> payload, string? signature)
    {
        if (signature is not { Length: 64 }) return false;
        return ServiceHosting.SecretEquals(Sign(payload), signature.ToUpperInvariant());
    }
}

