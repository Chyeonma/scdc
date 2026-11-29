using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Permissions.Application;

namespace SCDC.Api.Tests.Community;

public sealed partial class CommunityApiTests
{
    [Fact]
    public async Task Policy_mutation_does_not_depend_on_the_concrete_HTTP_role_service()
    {
        var server = (await JsonAsync(await CreateAsync())).GetProperty("id").GetGuid();
        var role = (await JsonAsync(await RoleCreateAsync(server))).GetProperty("id").GetGuid();
        var invoked = false;
        using var decoratedFactory = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            var descriptor = services.Single(item => item.ServiceType == typeof(IRoleService));
            services.RemoveAll<IRoleService>();
            services.AddScoped<IRoleService>(provider => new RoleServiceDecorator(
                (IRoleService)ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!), () => invoked = true));
        }));
        using var client = decoratedFactory.CreateClient();
        using var response = await SendAsync(HttpMethod.Patch, $"/api/v1/servers/{server}/roles/{role}", _owner,
            new { expectedVersion = "1", name = "Renamed" }, client);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(invoked);
        var body = await JsonAsync(response);
        Assert.Equal("Renamed", body.GetProperty("name").GetString());
        Assert.Equal("2", body.GetProperty("version").GetString());
    }

    private sealed class RoleServiceDecorator(IRoleService inner, Action onUpdate) : IRoleService
    {
        public Task<Result<RolePage>> ListAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct)
            => inner.ListAsync(actor, server, limit, cursor, ct);
        public Task<Result<CreateRoleResult>> CreateAsync(AccountActor actor, Guid server, CreateRoleCommand command, CancellationToken ct)
            => inner.CreateAsync(actor, server, command, ct);
        public Task<Result<RoleView>> UpdateAsync(AccountActor actor, Guid server, Guid role, UpdateRoleCommand command, CancellationToken ct)
        { onUpdate(); return inner.UpdateAsync(actor, server, role, command, ct); }
        public Task<Result> DeleteAsync(AccountActor actor, Guid server, Guid role, string? version, CancellationToken ct)
            => inner.DeleteAsync(actor, server, role, version, ct);
        public Task<Result<MemberPage>> MembersAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct)
            => inner.MembersAsync(actor, server, limit, cursor, ct);
        public Task<Result<MemberRoles>> MemberRolesAsync(AccountActor actor, Guid server, Guid user, CancellationToken ct)
            => inner.MemberRolesAsync(actor, server, user, ct);
        public Task<Result<MemberRoles>> ReplaceAsync(AccountActor actor, Guid server, Guid user, ReplaceMemberRolesCommand command, CancellationToken ct)
            => inner.ReplaceAsync(actor, server, user, command, ct);
    }
}
