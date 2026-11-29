using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SCDC.Api.Tests.Infrastructure;
using SCDC.Api.Tests.Community;
using SCDC.Modules.Identity.Application;

namespace SCDC.Api.Tests.Identity;

public sealed class IdentityInputTests(SCDCWebApplicationFactory factory) : IClassFixture<SCDCWebApplicationFactory>
{
    private static RequestContext Context => new(null, null);
    private static JsonElement Corpus => JsonDocument.Parse(File.ReadAllText(Path.Combine(CommunityMigrationTests.RepoRoot, "docs/fixtures/account-inputs.json"))).RootElement;

    [Fact]
    public void Application_validation_uses_the_published_UTF16_corpus_after_normalization()
    {
        foreach (var row in Corpus.GetProperty("cases").EnumerateArray())
        {
            var field = row.GetProperty("field").GetString()!; var value = row.GetProperty("value").GetString()!;
            var input = new UpdateProfileCommand(Guid.NewGuid(), "Name", "Bio", "vi-VN", "UTC");
            input = field switch { "displayName" => input with { DisplayName = value }, "bio" => input with { Bio = value },
                "locale" => input with { Locale = value }, _ => input with { Timezone = value } };
            Assert.Equal(row.GetProperty("valid").GetBoolean(), IdentityValidation.ValidateProfile(input) is null);
            if (field == "displayName") Assert.Equal(row.GetProperty("valid").GetBoolean(), IdentityValidation.ValidateRegistration(new("valid_name", value, "a@example.test", "Password123", Context)) is null);
        }
        Assert.False(IdentityInput.IsText("bad\ud800value"));
        Assert.False(IdentityInput.IsText("bad\udc00value"));
    }

    [Fact]
    public async Task HTTP_profile_and_application_validate_the_same_canonical_values_and_persist_them()
    {
        using var client = factory.CreateClient();
        var user = await Actor(client, " Name ", " Password123 ");
        foreach (var row in Corpus.GetProperty("cases").EnumerateArray())
        {
            var field = row.GetProperty("field").GetString()!; var value = row.GetProperty("value").GetString()!;
            var body = new Dictionary<string, object?> { ["displayName"] = "Name", ["bio"] = "Bio", ["locale"] = "vi-VN", ["timezone"] = "UTC" };
            body[field] = value;
            using var response = await client.PatchAsJsonAsync("/api/v1/users/me", body);
            Assert.Equal(row.GetProperty("valid").GetBoolean() ? HttpStatusCode.OK : HttpStatusCode.BadRequest, response.StatusCode);
            if (!response.IsSuccessStatusCode) continue;
            var saved = await client.GetFromJsonAsync<JsonElement>("/api/v1/users/me");
            var expected = field == "bio" ? IdentityInput.OptionalText(value) : IdentityInput.Text(value);
            Assert.Equal(expected, saved.GetProperty(field).GetString());
        }
        using var exact = await client.PostAsJsonAsync("/api/v1/auth/login", new { login = user.Email, password = " Password123 " });
        using var trimmed = await client.PostAsJsonAsync("/api/v1/auth/login", new { login = user.Email, password = "Password123" });
        Assert.Equal(HttpStatusCode.OK, exact.StatusCode); Assert.Equal(HttpStatusCode.Unauthorized, trimmed.StatusCode);
    }

    [Fact]
    public async Task HTTP_registration_normalizes_before_length_checks_and_case_variant_uniqueness()
    {
        using var client = factory.CreateClient();
        var suffix = Guid.NewGuid().ToString("N")[..20];
        var username = "User_" + suffix;
        var body = new { username = "  " + username + "  ", displayName = "\u00a0" + string.Concat(Enumerable.Repeat("😀",32)) + "\u2003",
            email = "  " + username + "@EXAMPLE.TEST  ", password = " Password123 " };
        using var created = await client.PostAsJsonAsync("/api/v1/auth/register", body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var account = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(username, account.GetProperty("username").GetString());
        Assert.Equal(username.ToLowerInvariant() + "@example.test", account.GetProperty("email").GetString());
        using var duplicate = await client.PostAsJsonAsync("/api/v1/auth/register", body with { username = username.ToLowerInvariant() });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var overflow = await client.PostAsJsonAsync("/api/v1/auth/register", body with { username = "Other_" + suffix, email = "other_"+suffix+"@example.test", displayName = string.Concat(Enumerable.Repeat("😀",33)) });
        Assert.Equal(HttpStatusCode.BadRequest, overflow.StatusCode);
    }

    private static async Task<(string Email, Guid Id)> Actor(HttpClient client, string name, string password)
    {
        var username = "in_" + Guid.NewGuid().ToString("N")[..20]; var email = username+"@example.test";
        using var created = await client.PostAsJsonAsync("/api/v1/auth/register", new { username, displayName = name, email, password });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        using var verified = await client.PostAsJsonAsync("/api/v1/auth/verify-email", new { token = body.GetProperty("developmentVerificationToken").GetString() });
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { login = email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var auth = await login.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        return (email, body.GetProperty("userId").GetGuid());
    }
}
