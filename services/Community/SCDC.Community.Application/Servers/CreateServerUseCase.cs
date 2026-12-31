using SCDC.BuildingBlocks.Application.Results;
using SCDC.BuildingBlocks.Application.Text;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Servers.Domain;
using SCDC.Modules.Community.Features.Memberships.Domain;
using SCDC.Modules.Community.Features.Permissions.Domain;

namespace SCDC.Modules.Community.Features.Servers.Application;

internal sealed class CreateServerUseCase(IServerCreationAccess access, IServerCreationTransactions transactions,
    IServerCreationFingerprints fingerprints, TimeProvider clock)
{
    public async Task<Result<CreateServerResult>> ExecuteAsync(AccountActor actor, CreateServerCommand command, CancellationToken ct)
    {
        try
        {
            var input = Normalize(command);
            try
            {
                try { return Result.Success(await CreateOnceAsync(actor, input, ct)); }
                catch (ServerCreationFailure failure) when (failure.TransactionAborted && !ct.IsCancellationRequested)
                {
                    // PostgreSQL terminated the first transaction. Keep its operation ID and reacquire access.
                    return Result.Success(await CreateOnceAsync(actor, input, ct));
                }
            }
            catch (ServerCreationRaceException)
            {
                // The failed transaction has been disposed. Reauthorize and read the committed winner.
                var permit = await access.AcquireAsync(actor, input.Operation, ct);
                await using var transaction = await transactions.OpenAsync(permit, ct);
                var operation = await transaction.FindOperationAsync(input.Operation, ct)
                    ?? throw new InvalidOperationException("Committed operation winner was not found.");
                var replay = await ReplayAsync(transaction, actor, input, operation, ct);
                await transaction.CommitAsync(ct);
                return Result.Success(replay);
            }
        }
        catch (ServerCreationFailure failure) { return Result.Failure<CreateServerResult>(failure.Error); }
    }

    private async Task<CreateServerResult> CreateOnceAsync(AccountActor actor, ServerCreationInput input, CancellationToken ct)
    {
        var permit = await access.AcquireAsync(actor, input.Operation, ct);
        await using var transaction = await transactions.OpenAsync(permit, ct);
        var existing = await transaction.FindOperationAsync(input.Operation, ct);
        if (existing is not null)
        {
            var replay = await ReplayAsync(transaction, actor, input, existing, ct);
            await transaction.CommitAsync(ct);
            return replay;
        }
        var fingerprint = fingerprints.Create(actor.UserId, input);
        var now = clock.GetUtcNow();
        var id = Guid.CreateVersion7();
        var server = new Server
        {
            Id = id,
            OwnerUserId = actor.UserId,
            Name = input.Name,
            SearchName = UnicodeTextPolicy.NormalizeNameKey(input.Name),
            Slug = id.ToString("N"),
            Description = input.Description,
            Visibility = input.Visibility,
            CreatedAt = now,
            UpdatedAt = now
        };
        var owner = new Membership { ServerId = server.Id, UserId = actor.UserId, MembershipId = Guid.CreateVersion7(), JoinedAt = now };
        var everyone = new Role { Id = Guid.CreateVersion7(), ServerId = server.Id, CreatedAt = now, UpdatedAt = now };
        var operation = new ServerCreationOperation(actor.UserId, input.Operation, server.Id, 1,
            fingerprint.KeyId, fingerprint.Hash, now);
        await transaction.InsertAsync(server, owner, everyone, operation, ct);
        await transaction.AppendCreatedAsync(server.Id, actor.UserId, ct);
        var view = await transaction.ReadAsync(server.Id, false, ct) as ServerDetail
            ?? throw new InvalidOperationException("Created server detail was not found.");
        await transaction.CommitAsync(ct);
        return new(view, true);
    }

    private async Task<CreateServerResult> ReplayAsync(IServerCreationTransaction transaction, AccountActor actor,
        ServerCreationInput input, ServerCreationOperation operation, CancellationToken ct)
    {
        if (!fingerprints.Matches(actor.UserId, input, operation))
            throw new ServerCreationFailure(Error.Conflict("OPERATION_CONFLICT", "Operation key was used with different data."));
        var view = await transaction.ReadAsync(operation.ResourceId, true, ct)
            ?? throw new ServerCreationFailure(Error.NotFound("RESOURCE_NOT_FOUND", "Resource was not found."));
        if (view is not ServerDetail detail)
            throw new ServerCreationFailure(Error.Forbidden("PERMISSION_DENIED", "Active membership is required to read the operation result."));
        return new(detail, false);
    }

    private static ServerCreationInput Normalize(CreateServerCommand command)
    {
        var errors = new Dictionary<string, string[]>();
        Span<byte> idBytes = stackalloc byte[16];
        command.ClientOperationId.TryWriteBytes(idBytes, bigEndian: true, out _);
        if (command.ClientOperationId.Version != 4 || (idBytes[8] & 0xc0) != 0x80)
            errors["clientOperationId"] = ["A UUIDv4 with RFC variant is required."];
        var name = command.Name;
        if (name is null || !UnicodeTextPolicy.IsValidUnicode(name))
            errors["name"] = ["A valid Unicode name is required."];
        else
        {
            name = UnicodeTextPolicy.TrimWhitespace(name);
            if (!UnicodeTextPolicy.IsValidName(name, 2, 100))
                errors["name"] = ["Name must contain 2–100 UTF-16 units of single-line text."];
        }
        var description = UnicodeTextPolicy.NormalizeDescription(command.Description);
        if (description is not null && (!UnicodeTextPolicy.IsValidUnicode(description) || description.Length > 1000))
            errors["description"] = ["Description must be valid Unicode with at most 1,000 UTF-16 units."];
        if (command.Visibility is not ("public" or "private"))
            errors["visibility"] = ["Visibility must be public or private."];
        if (errors.Count > 0)
            throw new ServerCreationFailure(new ValidationError("VALIDATION_FAILED", "Invalid server data.", errors));
        return new(command.ClientOperationId, name!, description, command.Visibility == "private" ? (short)2 : (short)1);
    }
}
