using System.Text.Json;
using SCDC.Contracts.Identity;

namespace SCDC.Modules.Community.Application.Access;

internal sealed record CommunityPolicyCommand(string Kind, Guid ResourceId, JsonElement Data)
{
    public static CommunityPolicyCommand Create<T>(string kind, Guid resource, T value) => new(kind, resource, JsonSerializer.SerializeToElement(value));
    public T Read<T>() => Data.Deserialize<T>()!;
}
internal interface ICommunityPolicyChanges
{
    Task<T> ExecuteAsync<T>(AccountActor actor, Guid server, CommunityPolicyCommand command, CancellationToken ct);
}
