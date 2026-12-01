using Grpc.Core;
using SCDC.Contracts.Community;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Infrastructure.Transport;
using C = SCDC.Community.Grpc.V1;
using W = SCDC.Identity.Grpc.V1;

namespace SCDC.Community.Api.InternalRpc;

public sealed class CommunityAccessEndpoint(
    [FromKeyedServices(AccessOwner.Messaging)] IChannelAccessPermitIssuer permits)
    : C.CommunityAccess.CommunityAccessBase
{
    public override async Task<W.AccessReply> AcquirePermit(W.AccessRequest request, ServerCallContext context)
    {
        RpcPeerGuard.RequirePeer(context, "chat-service");
        if (request.Owner != W.Owner.Messaging)
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Peer cannot request permits for this owner."));
        var parsed = CommunityWire.ReadChannelAccessRequest(request);
        var permit = await permits.AcquireAsync(parsed, context.CancellationToken);
        return new W.AccessReply { Permit = CommunityWire.Write(permit) };
    }
}

