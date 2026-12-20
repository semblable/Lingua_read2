using System.Net;
using System.Net.Sockets;
using LinguaReadApi.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LinguaReadApi.Tests;

public class SmtpAccountMailTests
{
    [Theory]
    [InlineData(null, "other@example.test", true)]
    [InlineData("reader@example.test", "reader@example.test", true)]
    [InlineData("reader@example.test", "reader+tag@example.test", false)]
    [InlineData("reader@example.test", "Reader@example.test", false)]
    [InlineData("reader@example.test", "reader@example.test,other@example.test", false)]
    [InlineData("", "reader@example.test", false)]
    [InlineData("invalid", "invalid", false)]
    public void RestrictedDeliveryRequiresOneExactMailbox(string? restriction, string recipient, bool expected) =>
        Assert.Equal(expected, SmtpAccountMail.RecipientAllowed(restriction, recipient));

    [Theory]
    [InlineData("someone-else@example.test", true)]
    [InlineData("reader@example.test", false)]
    public async Task DeniedRecipientOrPlaintextNeverContactsTransport(string recipient, bool tls)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var config = new ConfigurationManager
        {
            ["Mail:Host"] = "127.0.0.1",
            ["Mail:Port"] = ((IPEndPoint)listener.LocalEndpoint).Port.ToString(),
            ["Mail:From"] = "test@example.test",
            ["Mail:OnlyRecipient"] = "reader@example.test",
            ["Mail:StartTls"] = tls.ToString()
        };
        var transport = new SmtpAccountMail(config, NullLogger<SmtpAccountMail>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        Assert.False(await transport.SendAsync(new(recipient, "Synthetic", "Proof"), timeout.Token));
        Assert.False(listener.Pending());
    }

    [Fact]
    public async Task MountedCredentialRejectsAmbiguousEmptyOrMissingSecretsAndReadsRotation()
    {
        var path = Path.GetTempFileName();
        try
        {
            var config = new ConfigurationManager { ["Mail:PasswordFile"] = path };
            Task<string?> Read() => SmtpAccountMail.PasswordAsync(config, CancellationToken.None);
            await Assert.ThrowsAsync<InvalidOperationException>(Read);
            await File.WriteAllTextAsync(path, "synthetic-one\r\n");
            Assert.Equal("synthetic-one", await Read());
            await File.WriteAllTextAsync(path, "synthetic-two");
            Assert.Equal("synthetic-two", await Read());
            config["Mail:Password"] = "conflicting";
            await Assert.ThrowsAsync<InvalidOperationException>(Read);
            config["Mail:Password"] = "";
            File.Delete(path);
            await Assert.ThrowsAsync<FileNotFoundException>(Read);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
