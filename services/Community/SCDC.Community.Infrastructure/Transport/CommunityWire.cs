using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using SCDC.Contracts.Community;
using SCDC.Contracts.Identity;
using SCDC.Contracts.Messaging;
using C = SCDC.Community.Grpc.V1;
using M = SCDC.Messaging.Grpc.V1;

namespace SCDC.Modules.Community.Infrastructure.Transport;

public static class CommunityWire
{
    public static C.CommunityScope Write(CommunityScope scope) => new()
    {
        Kind = checked((uint)scope.Kind), UserId = scope.UserId.ToString("D"), ServerId = scope.ServerId.ToString("D"),
        ChannelId = scope.ChannelId.ToString("D"), MembershipId = scope.MembershipId.ToString("D"),
        Permission = scope.Permission, Epoch = checked((ulong)scope.Epoch)
    };
    public static CommunityScope Read(C.CommunityScope scope) => new(checked((short)scope.Kind),
        Guid.Parse(scope.UserId), Guid.Parse(scope.ServerId), Guid.Parse(scope.ChannelId), Guid.Parse(scope.MembershipId),
        scope.Permission, checked((long)scope.Epoch));
    public static C.CommunityFenceBatch Write(CommunityFenceBatch batch)
    {
        var result = new C.CommunityFenceBatch { OperationId = batch.OperationId.ToString("D"), BatchId = batch.BatchId.ToString("D"), RoutingGeneration = checked((ulong)batch.RoutingGeneration) };
        result.Scopes.AddRange(batch.Scopes.Select(Write)); return result;
    }
    public static CommunityFenceBatch Read(C.CommunityFenceBatch batch) => new(Guid.Parse(batch.OperationId), Guid.Parse(batch.BatchId),
        checked((long)batch.RoutingGeneration), batch.Scopes.Select(Read).ToArray());
    public static C.CommunityFenceReceipt Write(CommunityFenceReceipt receipt) => new()
    { Owner = (SCDC.Identity.Grpc.V1.Owner)(int)receipt.Owner, Batch = Write(receipt.Batch) };
    public static CommunityFenceReceipt Read(C.CommunityFenceReceipt receipt) => new((AccessOwner)(int)receipt.Owner,
        Read(receipt.Batch ?? throw new FormatException()));
    public static M.PrepareChannel Write(PrepareChannel value) => new()
    {
        OperationId = value.OperationId.ToString("D"), ChannelId = value.ChannelId.ToString("D"), ServerId = value.ServerId.ToString("D"),
        ActorId = value.ActorId.ToString("D"), CreatedAt = Timestamp.FromDateTimeOffset(value.CreatedAt),
        Fingerprint = ByteString.CopyFrom(value.Fingerprint), RoutingGeneration = checked((ulong)value.RoutingGeneration), ChannelEpoch = checked((ulong)value.ChannelEpoch)
    };
    public static PrepareChannel Read(M.PrepareChannel value) => new(Guid.Parse(value.OperationId), Guid.Parse(value.ChannelId),
        Guid.Parse(value.ServerId), Guid.Parse(value.ActorId), (value.CreatedAt ?? throw new FormatException()).ToDateTimeOffset(),
        value.Fingerprint.ToByteArray(), checked((long)value.RoutingGeneration), checked((long)value.ChannelEpoch));
    public static M.ChannelDecision Write(ChannelDecision value) => new()
    {
        OperationId = value.OperationId.ToString("D"), ChannelId = value.ChannelId.ToString("D"), Fingerprint = ByteString.CopyFrom(value.Fingerprint),
        DecisionVersion = checked((ulong)value.DecisionVersion), RoutingGeneration = checked((ulong)value.RoutingGeneration), ChannelEpoch = checked((ulong)value.ChannelEpoch)
    };
    public static ChannelDecision Read(M.ChannelDecision value) => new(Guid.Parse(value.OperationId), Guid.Parse(value.ChannelId),
        value.Fingerprint.ToByteArray(), checked((long)value.DecisionVersion), checked((long)value.RoutingGeneration), checked((long)value.ChannelEpoch));
    public static M.ProvisionStatus Write(ProvisionStatus? value) => value is null ? new() { Missing = true } : new()
    {
        OperationId = value.OperationId.ToString("D"), ChannelId = value.ChannelId.ToString("D"),
        Phase = (M.ProvisionPhase)((int)value.Phase + 1), DecisionVersion = checked((ulong)value.DecisionVersion), CleanupPending = value.CleanupPending
    };
    public static ProvisionStatus? Read(M.ProvisionStatus value)
    {
        if (value.Missing)
        {
            if (value.OperationId.Length != 0 || value.ChannelId.Length != 0 || (int)value.Phase != 0 || value.DecisionVersion != 0 || value.CleanupPending) throw new FormatException();
            return null;
        }
        if ((int)value.Phase is < 1 or > 3) throw new FormatException();
        if (value.DecisionVersion != ((int)value.Phase == 1 ? 0UL : 1UL)) throw new FormatException();
        return new(Guid.Parse(value.OperationId), Guid.Parse(value.ChannelId), (ProvisionPhase)((int)value.Phase - 1), checked((long)value.DecisionVersion), value.CleanupPending);
    }
    public static C.ChannelReadyPermit Write(ChannelReadyPermit value)
    {
        var result = new C.ChannelReadyPermit { OperationId = value.OperationId.ToString("D"), ChannelId = value.ChannelId.ToString("D"), ServerId = value.ServerId.ToString("D"),
            Fingerprint = ByteString.CopyFrom(value.Fingerprint), Identity = IdentityWire.Write(value.Identity),
            IssuedAt = Timestamp.FromDateTimeOffset(value.IssuedAt), ExpiresAt = Timestamp.FromDateTimeOffset(value.ExpiresAt) };
        result.Scopes.AddRange(value.Scopes.Select(Write)); return result;
    }
    public static ChannelReadyPermit Read(C.ChannelReadyPermit value) => new(Guid.Parse(value.OperationId), Guid.Parse(value.ChannelId), Guid.Parse(value.ServerId),
        value.Fingerprint.ToByteArray(), IdentityWire.Read(value.Identity ?? throw new FormatException()), value.Scopes.Select(Read).ToArray(),
        (value.IssuedAt ?? throw new FormatException()).ToDateTimeOffset(), (value.ExpiresAt ?? throw new FormatException()).ToDateTimeOffset());
    public static SCDC.Identity.Grpc.V1.AccessRequest Write(ChannelAccessRequest request, AccessOwner owner) => new()
    {
        Actor = new SCDC.Identity.Grpc.V1.Actor
        {
            UserId = request.Actor.UserId.ToString("D"),
            SessionId = request.Actor.SessionId.ToString("D"),
            SecurityStamp = request.Actor.SecurityStamp.ToString("D")
        },
        Owner = (SCDC.Identity.Grpc.V1.Owner)(int)owner,
        Purpose = (SCDC.Identity.Grpc.V1.Purpose)(int)request.Purpose,
        ResourceId = request.ChannelId.ToString("D"),
        ServerId = request.ServerId.ToString("D"),
        ChannelId = request.ChannelId.ToString("D"),
        OperationId = request.OperationId.ToString("D"),
        ExpectedMembershipId = request.ExpectedMembershipId?.ToString("D") ?? "",
        RoutingGeneration = checked((ulong)request.RoutingGeneration),
        Context = (SCDC.Identity.Grpc.V1.AccessContext)(int)request.Context,
        AccessExpiresAt = Timestamp.FromDateTimeOffset(request.Actor.AccessExpiresAt)
    };
    public static ChannelAccessRequest ReadChannelAccessRequest(SCDC.Identity.Grpc.V1.AccessRequest request)
    {
        if (request.Actor is null || request.AccessExpiresAt is null
            || request.PeerId.Length != 0 || request.PermissionCode.Length != 0 || request.PeerSessionId.Length != 0)
            throw new FormatException();
        var serverId = Guid.Parse(request.ServerId);
        var channelId = Guid.Parse(request.ChannelId);
        var resourceId = Guid.Parse(request.ResourceId);
        if (resourceId != channelId) throw new FormatException();
        return new(
            new(Guid.Parse(request.Actor.UserId), Guid.Parse(request.Actor.SessionId), Guid.Parse(request.Actor.SecurityStamp), request.AccessExpiresAt.ToDateTimeOffset()),
            (IdentityPurpose)(int)request.Purpose,
            serverId,
            channelId,
            Guid.Parse(request.OperationId),
            request.ExpectedMembershipId.Length == 0 ? null : Guid.Parse(request.ExpectedMembershipId),
            checked((long)request.RoutingGeneration),
            (IdentityAccessContext)(int)request.Context);
    }
    public static SCDC.Identity.Grpc.V1.ScopeStamp WriteStamp(CommunityScope scope) => new()
    {
        Scope = new SCDC.Identity.Grpc.V1.ScopeRef
        {
            Authority = SCDC.Identity.Grpc.V1.Authority.Community,
            Kind = (SCDC.Identity.Grpc.V1.ScopeKind)scope.Kind,
            UserId = scope.UserId == Guid.Empty ? "" : scope.UserId.ToString("D"),
            ServerId = scope.ServerId.ToString("D"),
            ChannelId = scope.ChannelId == Guid.Empty ? "" : scope.ChannelId.ToString("D"),
            MembershipId = scope.MembershipId == Guid.Empty ? "" : scope.MembershipId.ToString("D"),
            PermissionCode = scope.Permission
        },
        Epoch = checked((ulong)scope.Epoch)
    };
    public static CommunityScope ReadStamp(SCDC.Identity.Grpc.V1.ScopeStamp stamp)
    {
        var scope = stamp.Scope ?? throw new FormatException();
        if (scope.Authority != SCDC.Identity.Grpc.V1.Authority.Community || scope.SessionId.Length != 0 || stamp.Epoch == 0)
            throw new FormatException();
        var serverId = Guid.Parse(scope.ServerId);
        return scope.Kind switch
        {
            SCDC.Identity.Grpc.V1.ScopeKind.Membership when scope.ChannelId.Length == 0 && scope.PermissionCode.Length == 0 =>
                new(3, Guid.Parse(scope.UserId), serverId, Guid.Empty, Guid.Parse(scope.MembershipId), "", checked((long)stamp.Epoch)),
            SCDC.Identity.Grpc.V1.ScopeKind.ChannelAccess when scope.PermissionCode.Length == 0 =>
                new(4, Guid.Parse(scope.UserId), serverId, Guid.Parse(scope.ChannelId), Guid.Parse(scope.MembershipId), "", checked((long)stamp.Epoch)),
            SCDC.Identity.Grpc.V1.ScopeKind.ChannelLifecycle when scope.UserId.Length == 0 && scope.MembershipId.Length == 0 && scope.PermissionCode.Length == 0 =>
                new(6, Guid.Empty, serverId, Guid.Parse(scope.ChannelId), Guid.Empty, "", checked((long)stamp.Epoch)),
            _ => throw new FormatException()
        };
    }
    public static SCDC.Identity.Grpc.V1.Permit Write(ChannelAccessPermit permit)
    {
        var req = Write(permit.Request, permit.Owner);
        var wire = new SCDC.Identity.Grpc.V1.Permit
        {
            PermitId = permit.Id.ToString("D"),
            Issuer = SCDC.Identity.Grpc.V1.Authority.Community,
            Owner = req.Owner,
            Actor = req.Actor,
            Purpose = req.Purpose,
            ResourceId = req.ResourceId,
            OperationId = req.OperationId,
            RoutingGeneration = req.RoutingGeneration,
            IssuedAt = Timestamp.FromDateTimeOffset(permit.IssuedAt),
            ExpiresAt = Timestamp.FromDateTimeOffset(permit.ExpiresAt),
            Request = req
        };
        wire.Scopes.AddRange(permit.Scopes.Select(WriteStamp));
        return wire;
    }
    public static ChannelAccessPermit ReadChannelAccessPermit(SCDC.Identity.Grpc.V1.Permit wire)
    {
        if (wire.Issuer != SCDC.Identity.Grpc.V1.Authority.Community || wire.Request is null || wire.IssuedAt is null || wire.ExpiresAt is null
            || wire.Owner != wire.Request.Owner || !Equals(wire.Actor, wire.Request.Actor) || wire.Purpose != wire.Request.Purpose
            || wire.ResourceId != wire.Request.ResourceId || wire.PeerId.Length != 0
            || wire.OperationId != wire.Request.OperationId || wire.RoutingGeneration != wire.Request.RoutingGeneration)
            throw new FormatException();
        return new(
            Guid.Parse(wire.PermitId),
            (AccessOwner)(int)wire.Owner,
            ReadChannelAccessRequest(wire.Request),
            wire.Scopes.Select(ReadStamp).ToArray(),
            wire.IssuedAt.ToDateTimeOffset(),
            wire.ExpiresAt.ToDateTimeOffset());
    }
}
