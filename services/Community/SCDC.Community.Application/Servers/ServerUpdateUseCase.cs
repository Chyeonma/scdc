using SCDC.BuildingBlocks.Application.Results;
using SCDC.BuildingBlocks.Application.Text;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Admission;

namespace SCDC.Modules.Community.Features.Servers.Application;

internal sealed class ServerUpdateUseCase(IServerUpdateTransactions transactions, TimeProvider clock)
{
    public Task<Result<ServerDetail>> MetadataAsync(AccountActor actor, Guid server, UpdateServerCommand command, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(async () =>
        {
            AdmissionRules.Version(command.ExpectedVersion);
            if (!command.HasName && !command.HasDescription && !command.HasVisibility)
                throw AdmissionRules.Invalid("body", "Supply at least one metadata field.");
            string? name = null, description = null;
            if (command.HasName)
            {
                name = command.Name is null ? null : UnicodeTextPolicy.TrimWhitespace(command.Name);
                if (name is null || !UnicodeTextPolicy.IsValidUnicode(name) || !UnicodeTextPolicy.IsValidName(name, 2, 100))
                    throw AdmissionRules.Invalid("name", "Name must contain 2–100 UTF-16 units of single-line text.");
            }
            if (command.HasDescription)
            {
                description = UnicodeTextPolicy.NormalizeDescription(command.Description);
                if (description is not null && (!UnicodeTextPolicy.IsValidUnicode(description) || description.Length > 1000))
                    throw AdmissionRules.Invalid("description", "Description must contain at most 1,000 valid UTF-16 units.");
            }
            if (command.HasVisibility && command.Visibility is not ("public" or "private"))
                throw AdmissionRules.Invalid("visibility", "Visibility must be public or private.");
            await using var work = await transactions.OpenAsync(actor, server, true, ct);
            var current = await work.ReadAsync(ct);
            AdmissionRules.MatchVersion(current.Version, command.ExpectedVersion);
            var nextName = command.HasName ? name! : current.Name;
            var nextDescription = command.HasDescription ? description : current.Description;
            var nextVisibility = command.HasVisibility ? command.Visibility! : current.Visibility;
            if (nextName != current.Name || nextDescription != current.Description || nextVisibility != current.Visibility)
            {
                AdmissionRules.Capacity(work.Server.Version, work.Server.AccessVersion);
                if (current.Visibility == "public" && nextVisibility == "private")
                    await work.CancelPendingRequestsAsync(clock.GetUtcNow(), ct);
                await work.UpdateMetadataAsync(nextName, nextDescription, nextVisibility == "private" ? (short)2 : (short)1, ct);
                await work.AppendChangedAsync("server_updated", ct);
            }
            var result = await work.ReadAsync(ct);
            await work.CommitAsync(ct);
            return result;
        });

    public Task<Result<ServerDetail>> JoinModeAsync(AccountActor actor, Guid server, UpdateJoinModeCommand command, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(async () =>
        {
            AdmissionRules.Version(command.ExpectedVersion);
            if (command.JoinMode is not ("immediate" or "approval"))
                throw AdmissionRules.Invalid("joinMode", "Join mode must be immediate or approval.");
            await using var work = await transactions.OpenAsync(actor, server, false, ct);
            var current = await work.ReadAsync(ct);
            AdmissionRules.MatchVersion(current.Version, command.ExpectedVersion);
            if (current.JoinMode != command.JoinMode)
            {
                AdmissionRules.Capacity(work.Server.Version, work.Server.AccessVersion);
                await work.UpdateJoinModeAsync(command.JoinMode == "approval" ? (short)2 : (short)1, ct);
                await work.AppendChangedAsync("join_mode_changed", ct);
            }
            var result = await work.ReadAsync(ct);
            await work.CommitAsync(ct);
            return result;
        });
}
