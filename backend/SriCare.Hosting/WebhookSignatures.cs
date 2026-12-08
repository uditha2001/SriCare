using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace SriCare.Hosting;

public sealed class WebhookSignatures(IConfiguration configuration)
{
    private byte[]? Secret()
    {
        var secret = configuration["Security:WebhookKey"];
        if (secret is null || Encoding.UTF8.GetByteCount(secret) < 32)
            return null;
        return Encoding.UTF8.GetBytes(secret);
    }

    public string? Sign(ReadOnlySpan<byte> payload)
    {
        var secret = Secret();
        if (secret is null) return null;
        return Convert.ToHexString(HMACSHA256.HashData(secret, payload));
    }

    public bool Verify(ReadOnlySpan<byte> payload, string? signature)
    {
        var expected = Sign(payload);
        if (expected is null) return true;
        if (signature is not { Length: 64 }) return false;
        return ServiceHosting.SecretEquals(expected, signature.ToUpperInvariant());
    }
}

