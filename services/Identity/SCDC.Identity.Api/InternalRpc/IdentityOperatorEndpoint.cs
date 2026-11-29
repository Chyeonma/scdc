using System.Security.Cryptography;
using Grpc.Core;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Identity.Application;
using W = SCDC.Identity.Grpc.V1;

namespace SCDC.Identity.Api.InternalRpc;

public sealed class IdentityOperatorEndpoint(IAccountOperator accounts) : W.IdentityOperator.IdentityOperatorBase
{
    private static OperatorCredential Credential(ServerCallContext context) => new(
        context.GetHttpContext().Connection.ClientCertificate!.GetCertHashString(HashAlgorithmName.SHA256));

    public override async Task<W.OperatorAccount> Inspect(W.OperatorTarget request, ServerCallContext context)
    {
        var result = await accounts.InspectAsync(Credential(context), request.Environment, Guid.Parse(request.UserId), context.CancellationToken);
        var value = Value(result);
        return new() { UserId = value.UserId.ToString("D"), Status = value.Status, Version = value.Version, EmailVerified = value.EmailVerified };
    }
    public override async Task<W.OperatorResult> Execute(W.OperatorCommand request, ServerCallContext context)
    {
        if (request.Target is null) throw new FormatException();
        return Reply(Value(await accounts.ExecuteAsync(Credential(context), new(Guid.Parse(request.OperationId),
            request.Target.Environment, Guid.Parse(request.Target.UserId), request.Action, request.ExpectedVersion,
            request.ExpectedStatus, request.Decision, request.Reason), context.CancellationToken)));
    }
    public override async Task<W.OperatorResult> GetOperation(W.OperatorStatusQuery request, ServerCallContext context)
    {
        if (request.Target is null) throw new FormatException();
        return Reply(Value(await accounts.StatusAsync(Credential(context), request.Target.Environment, Guid.Parse(request.Target.UserId),
            Guid.Parse(request.OperationId), context.CancellationToken)));
    }
    private static W.OperatorResult Reply(AccountOperationResult result) => new()
        { OperationId = result.OperationId.ToString("D"), Phase = result.Phase, Version = result.Version };
    private static T Value<T>(Result<T> result)
    {
        if (result.IsSuccess) return result.Value;
        throw new RpcException(new Status(result.Error.Type switch
        {
            ErrorType.Forbidden => StatusCode.PermissionDenied, ErrorType.NotFound => StatusCode.NotFound,
            ErrorType.Validation => StatusCode.InvalidArgument, _ => StatusCode.FailedPrecondition
        }, "Account operation rejected."), new Metadata { { "operator-error-code", result.Error.Code } });
    }
}
