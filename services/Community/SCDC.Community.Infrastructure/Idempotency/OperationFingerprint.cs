using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SCDC.Modules.Community.Features.Permissions.Domain;

namespace SCDC.Modules.Community.Infrastructure.Idempotency;

internal static class OperationFingerprint
{
    public static byte[] ComputeInvitation(byte[] key, Guid actor, Guid server,
        SCDC.Modules.Community.Features.Invitations.Application.InvitationCreationInput value, short version = 1)
    {
        if (version != 1) throw new FingerprintKeyUnavailableException();
        using var input = new MemoryStream();
        input.Write(Encoding.ASCII.GetBytes("SCDC.Community.Write.v1\0" + value.Kind + "\0"));
        WriteGuid(input, actor); WriteGuid(input, server); WriteGuid(input, value.Operation);
        input.WriteByte(value.ExpiresInSeconds is null ? (byte)0 : (byte)1);
        if (value.ExpiresInSeconds is int expiry) WriteInt(input, expiry);
        input.WriteByte(value.MaxUses is null ? (byte)0 : (byte)1);
        if (value.MaxUses is int max) WriteInt(input, max);
        input.WriteByte(value.Recipient is null ? (byte)0 : (byte)1);
        if (value.Recipient is Guid recipient) WriteGuid(input, recipient);
        return HMACSHA256.HashData(key, input.ToArray());
    }
    public static byte[] ComputeChannel(byte[] key, Guid actor, Guid server, Guid operation, string name,
        string? topic, short kind, short version = 1)
    {
        if (version != 1) throw new FingerprintKeyUnavailableException();
        using var body = new MemoryStream();
        WriteString(body, name);
        body.WriteByte(topic is null ? (byte)0 : (byte)1);
        if (topic is not null) WriteString(body, topic);
        body.WriteByte((byte)kind);
        using var input = new MemoryStream();
        input.Write(Encoding.ASCII.GetBytes("SCDC.Community.Write.v1\0create_channel\0"));
        WriteGuid(input, actor); WriteGuid(input, server); WriteGuid(input, operation);
        WriteInt(input, checked((int)body.Length)); input.Write(body.ToArray());
        return HMACSHA256.HashData(key, input.ToArray());
    }
    public static byte[] ComputeRole(byte[] key, Guid actor, Guid server, Guid operation, string name,
        IReadOnlyList<string> permissions, short version = 1)
    {
        if (version != 1) throw new FingerprintKeyUnavailableException();
        using var body = new MemoryStream();
        WriteString(body, name);
        body.WriteByte(ManagementPermissions.Mask(permissions));
        using var input = new MemoryStream();
        input.Write(Encoding.ASCII.GetBytes("SCDC.Community.Write.v1\0create_role\0"));
        WriteGuid(input, actor);
        WriteGuid(input, server);
        WriteGuid(input, operation);
        WriteInt(input, checked((int)body.Length));
        input.Write(body.ToArray());
        return HMACSHA256.HashData(key, input.ToArray());
    }
    public static byte[] Compute(byte[] key, Guid actor, Guid operation, string name, string? description, short visibility, short version = 1)
    {
        if (version != 1)
            throw new FingerprintKeyUnavailableException();
        using var body = new MemoryStream();
        WriteString(body, name);
        body.WriteByte(description is null ? (byte)0 : (byte)1);
        if (description is not null)
            WriteString(body, description);
        body.WriteByte((byte)visibility);
        using var input = new MemoryStream();
        input.Write(Encoding.ASCII.GetBytes("SCDC.Community.Write.v1\0create_server\0"));
        WriteGuid(input, actor);
        WriteGuid(input, Guid.Empty);
        WriteGuid(input, operation);
        WriteInt(input, checked((int)body.Length));
        input.Write(body.ToArray());
        return HMACSHA256.HashData(key, input.ToArray());
    }
    private static void WriteGuid(Stream stream, Guid value)
    {
        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes, bigEndian: true, out _);
        stream.Write(bytes);
    }
    private static void WriteInt(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }
    private static void WriteString(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteInt(stream, bytes.Length);
        stream.Write(bytes);
    }
}
