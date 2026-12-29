using Microsoft.AspNetCore.Http;
using System.Net.Http.Json;
using SCDC.Media.Api;
using SCDC.Media.Domain;

namespace SCDC.Media.Tests;

public sealed class GroupDirectoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Membership_uses_the_requesting_session_and_the_requested_group(bool member)
    {
        var user = Guid.NewGuid();
        var id = Guid.NewGuid();
        var roster = new GroupRoster(id, "Group", [member ? user : Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()]);
        using var client = new HttpClient(new Messaging(roster)) { BaseAddress = new Uri("http://chat-service:8080/") };
        var http = new DefaultHttpContext();
        http.Request.Headers.Authorization = "Bearer test-session";
        var directory = new GroupDirectory(client);
        if (member)
            Assert.Equal(roster.Members, (await directory.Read(id, user, http, default)).Members);
        else
            Assert.Equal(403, (await Assert.ThrowsAsync<MediaProblem>(() => directory.Read(id, user, http, default))).Status);
    }

    private sealed class Messaging(GroupRoster roster) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal($"/api/v1/group-conversations/{roster.Id}/call-members", request.RequestUri!.AbsolutePath);
            Assert.Equal("Bearer test-session", request.Headers.Authorization?.ToString());
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(roster) });
        }
    }
}
