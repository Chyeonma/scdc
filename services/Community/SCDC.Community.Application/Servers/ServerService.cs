using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;

namespace SCDC.Modules.Community.Features.Servers.Application;

internal interface IServerQueries
{
    Task<Result<MyServerPage>> ListAsync(AccountActor actor, int limit, string? cursor, CancellationToken ct);
    Task<Result<ServerPage>> SearchAsync(AccountActor actor, string? query, int limit, string? cursor, CancellationToken ct);
    Task<Result<ServerSummary>> GetAsync(AccountActor actor, Guid server, CancellationToken ct);
    Task<Result<MembershipView>> GetMembershipAsync(AccountActor actor, Guid server, CancellationToken ct);
}
internal sealed class ServerService(CreateServerUseCase create, ServerUpdateUseCase update, IServerQueries queries) : IServerService
{
    public Task<Result<CreateServerResult>> CreateAsync(AccountActor actor, CreateServerCommand command, CancellationToken ct)
        => create.ExecuteAsync(actor, command, ct);
    public Task<Result<MyServerPage>> ListAsync(AccountActor actor, int limit, string? cursor, CancellationToken ct)
        => queries.ListAsync(actor, limit, cursor, ct);
    public Task<Result<ServerPage>> SearchAsync(AccountActor actor, string? query, int limit, string? cursor, CancellationToken ct)
        => queries.SearchAsync(actor, query, limit, cursor, ct);
    public Task<Result<ServerSummary>> GetAsync(AccountActor actor, Guid server, CancellationToken ct)
        => queries.GetAsync(actor, server, ct);
    public Task<Result<MembershipView>> GetMembershipAsync(AccountActor actor, Guid server, CancellationToken ct)
        => queries.GetMembershipAsync(actor, server, ct);
    public Task<Result<ServerDetail>> UpdateAsync(AccountActor actor, Guid server, UpdateServerCommand command, CancellationToken ct)
        => update.MetadataAsync(actor, server, command, ct);
    public Task<Result<ServerDetail>> UpdateJoinModeAsync(AccountActor actor, Guid server, UpdateJoinModeCommand command, CancellationToken ct)
        => update.JoinModeAsync(actor, server, command, ct);
}
