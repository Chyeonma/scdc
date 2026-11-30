using SCDC.Contracts.Identity;

namespace SCDC.Modules.Community.Features.Servers.Application;

public sealed record UpdateServerCommand(string? ExpectedVersion, bool HasName, string? Name,
    bool HasDescription, string? Description, bool HasVisibility, string? Visibility);
public sealed record UpdateJoinModeCommand(string? ExpectedVersion, string? JoinMode);
internal interface IServerUpdateTransactions
{
    Task<IServerUpdateTransaction> OpenAsync(AccountActor actor, Guid server, bool metadata, CancellationToken ct);
}
internal interface IServerUpdateTransaction : SCDC.Modules.Community.Application.Admission.IAdmissionTransaction
{
    Task<ServerDetail> ReadAsync(CancellationToken ct);
    Task UpdateMetadataAsync(string name, string? description, short visibility, CancellationToken ct);
    Task UpdateJoinModeAsync(short mode, CancellationToken ct);
    Task CancelPendingRequestsAsync(DateTimeOffset now, CancellationToken ct);
    Task AppendChangedAsync(string reason, CancellationToken ct);
}
