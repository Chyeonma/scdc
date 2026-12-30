using System.Net;
using SCDC.Media.Domain;

namespace SCDC.Media.Api;

public sealed record GroupRoster(Guid Id, string Name, Guid[] Members);

// Messaging checks the authenticated user's membership. Never accept a client-supplied roster.
public sealed class GroupDirectory(HttpClient client)
{
    public async Task<GroupRoster> Read(Guid groupId, Guid userId, HttpContext http, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/v1/group-conversations/{groupId}/call-members");
        request.Headers.Authorization = System.Net.Http.Headers.AuthenticationHeaderValue.Parse(http.Request.Headers.Authorization.ToString());
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            throw new MediaProblem(404, "Media.NotFound", "Group unavailable.");
        response.EnsureSuccessStatusCode();
        var group = await response.Content.ReadFromJsonAsync<GroupRoster>(ct);
        if (group?.Id != groupId || group.Members is not { Length: >= 2 and <= 10 }
            || !group.Members.Contains(userId) || group.Members.Distinct().Count() != group.Members.Length)
            throw new MediaProblem(403, "Media.NotMember", "Group membership required.");
        return group;
    }
}
