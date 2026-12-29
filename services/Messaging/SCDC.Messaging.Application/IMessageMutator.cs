using SCDC.BuildingBlocks.Application.Results;
using SCDC.Messaging.Domain;
namespace SCDC.Messaging.Application;

public sealed record MutateMessage(Guid ActorId, Guid SessionId, Guid SecurityStamp,
    Guid ConversationId, Guid MessageId, string? ExpectedVersion, string? Content, bool Delete, DateTimeOffset AccessExpiresAt = default,
    ConversationKind Kind = ConversationKind.Direct, bool Confirmed = false);
public interface IMessageMutator
{
    Task<Result<MessageResponse>> MutateAsync(MutateMessage command, CancellationToken cancellationToken);
}
