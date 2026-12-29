using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace SCDC.Messaging.Infrastructure.Security;

internal sealed class MessageContentEncryption
{
    // The leading control character is excluded by the message text policy.
    internal const string Prefix = "\u0001scdc-content-v1:";
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("SCDC.Messaging.MessageContent.v1");
    private readonly byte[]? key;

    public MessageContentEncryption(IConfiguration configuration)
    {
        var file = configuration["MessageContentEncryption:KeyFile"];
        if (string.IsNullOrWhiteSpace(file)) return;
        key = File.ReadAllBytes(file);
        if (key.Length != 32) throw new InvalidOperationException("The message content key must contain exactly 32 bytes.");
    }

    internal bool Enabled => key is not null;

    public string Protect(string plaintext)
    {
        if (key is null) return plaintext;
        var bytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            var packet = new byte[12 + 16 + bytes.Length];
            var nonce = packet.AsSpan(0, 12);
            var tag = packet.AsSpan(12, 16);
            RandomNumberGenerator.Fill(nonce);
            using var cipher = new AesGcm(key, tag.Length);
            cipher.Encrypt(nonce, bytes, packet.AsSpan(28), tag, Purpose);
            return Prefix + Convert.ToBase64String(packet);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public string Unprotect(string value)
    {
        if (!value.StartsWith(Prefix, StringComparison.Ordinal)) return value;
        if (key is null) throw new CryptographicException("The message content key is unavailable.");
        var packet = Convert.FromBase64String(value[Prefix.Length..]);
        if (packet.Length < 28) throw new CryptographicException("Invalid encrypted message content.");
        var plaintext = new byte[packet.Length - 28];
        try
        {
            using var cipher = new AesGcm(key, 16);
            cipher.Decrypt(packet.AsSpan(0, 12), packet.AsSpan(28), packet.AsSpan(12, 16), plaintext, Purpose);
            return Encoding.UTF8.GetString(plaintext);
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }
}
