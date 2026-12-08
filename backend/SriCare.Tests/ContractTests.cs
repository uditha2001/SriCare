using Microsoft.Extensions.Configuration;
using SriCare.Contracts;
using SriCare.CustomerService;
using SriCare.Hosting;
using Xunit;

namespace SriCare.Tests;

public sealed class ContractTests
{
    [Theory]
    [InlineData("0700000001", "+94700000001")]
    [InlineData("0094 70 000 0001", "+94700000001")]
    [InlineData("+94 (70) 000-0001", "+94700000001")]
    [InlineData("0110000000", null)]
    [InlineData("+9470000000１", null)]
    [InlineData(null, null)]
    public void NormalizesSriLankanMobileNumbers(string? input, string? expected) =>
        Assert.Equal(expected, MobileNumbers.Normalize(input));

    [Fact]
    public void WebhookSignatureBindsTheRawBody()
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Security:WebhookKey"] = new string('k', 32)
        }).Build();
        var signatures = new WebhookSignatures(settings);
        var signature = signatures.Sign("""{"status":"Succeeded"}"""u8);
        Assert.True(signatures.Verify("""{"status":"Succeeded"}"""u8, signature));
        Assert.False(signatures.Verify("""{"status":"Failed"}"""u8, signature));
        Assert.False(signatures.Verify("""{"status":"Succeeded"}"""u8, null));
    }

    [Fact]
    public void AuthenticationNoticeIsRandomizedAndRejectsTampering()
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Security:NoticeKey"] = Convert.ToBase64String(new byte[32])
        }).Build();
        var protection = new NoticeProtection(settings);
        var encrypted = protection.Protect("123456");
        Assert.NotEqual(encrypted, protection.Protect("123456"));
        Assert.Equal("123456", protection.Unprotect(encrypted));
        var bytes = Convert.FromBase64String(encrypted);
        bytes[^1] ^= 1;
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => protection.Unprotect(Convert.ToBase64String(bytes)));
    }

    [Fact]
    public void OutboxPreservesEnvelopeAndLeavesPublicationPending()
    {
        var envelope = MessageEnvelope.Create(MessageTypes.BillGenerated, "correlation", new CustomerEvent(DemoData.CustomerOne, "bill"));
        var row = OutboxMessage.From(envelope);
        Assert.Equal(envelope.MessageId, row.Id);
        Assert.Equal(envelope.MessageType, row.MessageType);
        Assert.Contains("correlation", row.Payload);
        Assert.Null(row.ProcessedAt);
    }
}

