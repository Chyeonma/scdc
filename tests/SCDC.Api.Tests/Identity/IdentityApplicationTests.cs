using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Identity.Application;
using SCDC.Modules.Identity.Domain;

namespace SCDC.Api.Tests.Identity;

public sealed class IdentityApplicationTests
{
    private static readonly RequestContext Context = new("127.0.0.1", "unit-test", "browser");
    private static RegisterUserCommand Registration(string password = "Initial123") => new(" example ", " Example ", " Example@example.test ", password, Context);

    [Fact]
    public async Task Invalid_registration_does_not_access_persistence_or_issue_a_token()
    {
        var h = new Harness();
        var result = await h.Registration.RegisterAsync(Registration("short"), default);
        Assert.True(result.IsFailure); Assert.Equal(0, h.Queries); Assert.Equal(0, h.Issued);
    }

    [Fact]
    public async Task Registration_stages_pending_account_policy_audit_and_email_before_one_commit()
    {
        var h = new Harness();
        var result = await h.Registration.RegisterAsync(Registration(), default);
        Assert.True(result.IsSuccess); Assert.Null(result.Value.DevelopmentVerificationToken);
        Assert.Equal("example", h.AddedUser!.Username);
        Assert.Equal(UserStatus.PendingVerification, h.AddedUser.Status);
        Assert.Equal("Example", h.AddedUser.Profile!.DisplayName);
        Assert.Equal("Example@example.test", h.AddedUser.Emails.Single().Email);
        Assert.Equal(h.AddedUser.AccountTokens.Single().Id, h.Policy!.ActiveTokenId);
        Assert.Equal(h.AddedUser.Id, h.Queued!.Value.User.Id);
        Assert.Equal("opaque-1", h.Queued.Value.Raw);
        Assert.Single(h.Audit); Assert.Equal("registration_succeeded", h.Audit[0].EventType);
        Assert.Equal(1, h.Saves); Assert.Equal(1, h.Commits); Assert.Equal(1, h.Disposals);
    }

    [Fact]
    public async Task Concurrent_uniqueness_failure_returns_the_mapped_error_without_committing()
    {
        var h = new Harness { SaveResult = Result.Failure(IdentityErrors.UsernameTaken) };
        var result = await h.Registration.RegisterAsync(Registration(), default);
        Assert.Equal(IdentityErrors.UsernameTaken.Code, result.Error.Code);
        Assert.Equal(0, h.Commits); Assert.Equal(1, h.Disposals);
    }

    [Fact]
    public async Task Verification_token_expired_is_rejected_without_consuming_it()
    {
        var h = new Harness(); var user = h.User();
        h.Token = new()
        {
            Id = Guid.NewGuid(),
            User = user,
            UserId = user.Id,
            Purpose = AccountTokenPurpose.VerifyEmail,
            TokenHash = "hash",
            TargetValue = user.Emails.Single().Email,
            ExpiresAt = h.Now.AddSeconds(-1)
        };
        var result = await h.Registration.VerifyEmailAsync(new("opaque", Context), default);
        Assert.True(result.IsFailure); Assert.Null(h.Token.ConsumedAt);
        Assert.Equal(0, h.Commits); Assert.Equal(1, h.Disposals); Assert.Empty(h.Audit);
    }

    [Fact]
    public async Task Email_cooldown_does_not_issue_a_replacement_token_or_enqueue_mail()
    {
        var h = new Harness(); var user = h.User(); user.Emails.Single().VerifiedAt = null;
        h.CurrentUser = user; h.Policy = new() { UserId = user.Id, Purpose = AccountTokenPurpose.VerifyEmail, LastIssuedAt = h.Now };
        var result = await h.Registration.ResendVerificationAsync(new(user.Emails.Single().Email, Context), default);
        Assert.True(result.IsSuccess); Assert.Equal(0, h.Issued); Assert.Null(h.Queued); Assert.Equal(0, h.Commits);
    }

    [Fact]
    public async Task Reset_password_submits_a_typed_change_and_leaves_password_application_to_the_coordinator()
    {
        var h = new Harness(); var user = h.User(); var session = new AuthSession { Id = Guid.NewGuid(), User = user, UserId = user.Id };
        user.Sessions.Add(session);
        h.Token = new()
        {
            Id = Guid.NewGuid(),
            User = user,
            UserId = user.Id,
            Purpose = AccountTokenPurpose.ResetPassword,
            TokenHash = "hash",
            TargetValue = user.Emails.Single().Email,
            ExpiresAt = h.Now.AddMinutes(5)
        };
        h.Policy = new() { UserId = user.Id, Purpose = AccountTokenPurpose.ResetPassword, ActiveTokenId = h.Token.Id };
        var result = await h.Registration.ResetPasswordAsync(new("opaque", "NewPassword123", Context), default);
        Assert.True(result.IsSuccess);
        Assert.Equal("password_reset", h.Change!.Reason); Assert.Equal(h.Token.Id, h.Change.ResetTokenId);
        Assert.Equal(new[] { session.Id }, h.Change.SessionIds);
        Assert.Equal("hashed:NewPassword123", h.Change.PasswordHash);
        Assert.Equal("old-hash", user.PasswordCredential!.PasswordHash);
        Assert.Null(h.Policy.ActiveTokenId); Assert.Equal(1, h.Disposals);
    }

    [Fact]
    public async Task Fifth_failed_login_commits_lockout_without_issuing_or_publishing_a_session()
    {
        var h = new Harness(); var user = h.User(); h.CurrentUser = user;
        user.SecurityState!.FailedLoginCount = 4;
        var result = await h.Authentication.LoginAsync(new("example", "wrong", Context), default);
        Assert.True(result.IsFailure); Assert.Equal(5, user.SecurityState.FailedLoginCount);
        Assert.Equal(h.Now.AddMinutes(15), user.SecurityState.LockedUntil);
        Assert.Equal(1, h.Saves); Assert.Equal(1, h.Commits); Assert.Equal(0, h.Issued); Assert.Equal(0, h.Publications);
    }

    [Fact]
    public async Task Reused_refresh_token_starts_revocation_instead_of_rotating_again()
    {
        var h = new Harness(); var user = h.User(); h.CurrentUser = user;
        h.RefreshSession = new() { Id = Guid.NewGuid(), UserId = user.Id, User = user };
        h.Refresh = new() { Id = Guid.NewGuid(), SessionId = h.RefreshSession.Id, Session = h.RefreshSession, TokenHash = "hash", UsedAt = h.Now };
        var result = await h.Authentication.RefreshAsync(new("reused", Context), default);
        Assert.Equal(IdentityErrors.RefreshTokenReuse.Code, result.Error.Code);
        Assert.Equal("refresh_token_reuse", h.Change!.Reason);
        Assert.Equal(new[] { h.RefreshSession.Id }, h.Change.SessionIds);
        Assert.Equal(0, h.Issued); Assert.Equal(0, h.Publications);
    }

    private sealed class Harness : IdentityDataStub, IIdentityPasswordHasher, ITokenService, IAccountEmailQueue,
        IIdentitySecurityChanges, IIdentitySessionPublisher, IAuthenticatedSessionReader
    {
        public DateTimeOffset Now { get; } = new(2026, 11, 29, 1, 0, 0, TimeSpan.Zero);
        public int Queries, Issued, Saves, Commits, Disposals, Publications;
        public User? AddedUser, CurrentUser;
        public AccountToken? Token;
        public AccountTokenPolicy? Policy;
        public RefreshToken? Refresh;
        public AuthSession? RefreshSession;
        public (User User, AccountToken Token, string Raw)? Queued;
        public IdentitySecurityChange? Change;
        public List<SecurityEvent> Audit { get; } = [];
        public Result SaveResult { get; init; } = Result.Success();
        private IdentityApplicationPolicy Options => new()
        {
            SessionDays = 30,
            EmailVerificationTokenMinutes = 30,
            PasswordResetTokenMinutes = 30,
            MaxFailedLoginAttempts = 5,
            LockoutMinutes = 15,
            AccountTokenCooldownSeconds = 60
        };
        public RegistrationService Registration => new(this, this, this, Options, new FixedTime(Now), this, this);
        public AuthenticationService Authentication => new(this, this, this, Options, new FixedTime(Now), this, this, this);
        public User User()
        {
            var user = new User { Id = Guid.NewGuid(), Username = "example", Status = UserStatus.Active };
            user.Profile = new() { UserId = user.Id, User = user, DisplayName = "Example", Locale = "vi-VN", Timezone = "Asia/Ho_Chi_Minh" };
            user.SecurityState = new() { UserId = user.Id, User = user, SecurityStamp = Guid.NewGuid() };
            user.PasswordCredential = new() { UserId = user.Id, User = user, PasswordHash = "old-hash", HashAlgorithm = "test" };
            user.Emails.Add(new() { Id = Guid.NewGuid(), UserId = user.Id, User = user, Email = "example@example.test", IsPrimary = true, VerifiedAt = Now });
            return user;
        }
        public override Task<bool> UsernameExistsAsync(string value, CancellationToken ct) { Queries++; Assert.Equal("example", value); return Task.FromResult(false); }
        public override Task<bool> EmailExistsAsync(string value, CancellationToken ct) { Queries++; Assert.Equal("example@example.test", value); return Task.FromResult(false); }
        public override void Add(User value) => AddedUser = value;
        public override void Add(AccountTokenPolicy value) => Policy = value;
        public override void Add(SecurityEvent value) => Audit.Add(value);
        public override Task SaveAsync(CancellationToken ct) { Saves++; return Task.CompletedTask; }
        public override Task<Result> SaveRegistrationAsync(CancellationToken ct) { Saves++; return Task.FromResult(SaveResult); }
        public override Task<IIdentityTransaction> BeginAsync(Guid? user, CancellationToken ct) => Task.FromResult<IIdentityTransaction>(new Transaction(this));
        public override Task<Guid?> FindVerificationOwnerAsync(string hash, CancellationToken ct) => Task.FromResult((Guid?)Token!.UserId);
        public override Task<AccountToken?> FindVerificationTokenAsync(string hash, CancellationToken ct) => Task.FromResult(Token);
        public override Task<Guid?> FindPrimaryEmailOwnerAsync(string value, CancellationToken ct) => Task.FromResult((Guid?)CurrentUser!.Id);
        public override Task<UserEmail?> FindPrimaryEmailAsync(string value, CancellationToken ct) => Task.FromResult(CurrentUser!.Emails.SingleOrDefault());
        public override Task<AccountTokenPolicy?> FindTokenPolicyAsync(Guid? user, AccountTokenPurpose purpose, CancellationToken ct) => Task.FromResult(Policy);
        public override Task<Guid?> FindResetOwnerAsync(string hash, CancellationToken ct) => Task.FromResult((Guid?)Token!.UserId);
        public override Task<AccountToken?> FindResetTokenAsync(string hash, CancellationToken ct) => Task.FromResult(Token);
        public override Task<bool> IsActiveTokenAsync(AccountToken token, CancellationToken ct) => Task.FromResult(Policy?.ActiveTokenId == token.Id);
        public override Task<AccountTokenPolicy> RequireResetPolicyAsync(Guid user, CancellationToken ct) => Task.FromResult(Policy!);
        public override Task<Guid?> FindLoginOwnerAsync(string value, CancellationToken ct) => Task.FromResult((Guid?)CurrentUser!.Id);
        public override Task<User?> LoadLoginUserAsync(Guid user, CancellationToken ct) => Task.FromResult(CurrentUser);
        public override Task<Guid?> FindRefreshOwnerAsync(string hash, CancellationToken ct) => Task.FromResult((Guid?)CurrentUser!.Id);
        public override Task<RefreshToken?> LockRefreshTokenAsync(string hash, CancellationToken ct) => Task.FromResult(Refresh);
        public override Task<AuthSession> LoadRefreshSessionAsync(Guid session, CancellationToken ct) => Task.FromResult(RefreshSession!);
        public string HashPassword(User user, string password) => "hashed:" + password;
        public PasswordVerificationResult VerifyHashedPassword(User user, string hash, string password) => PasswordVerificationResult.Failed;
        public OpaqueToken CreateOpaqueToken() { Issued++; return new("opaque-" + Issued, "hash-" + Issued); }
        public string HashOpaqueToken(string token) => "hash";
        public IssuedAccessToken CreateAccessToken(User user, string name, Guid session, Guid stamp) => throw new NotSupportedException();
        public void Enqueue(User user, AccountToken token, string raw, DateTimeOffset now) => Queued = (user, token, raw);
        public Task AcceptAndCompleteAsync(Guid user, IdentitySecurityChange change, IIdentityTransaction transaction, CancellationToken ct)
        { Change = change; return Task.CompletedTask; }
        public Task PublishUserAsync(Guid user, CancellationToken ct) { Publications++; return Task.CompletedTask; }
        public Task<SessionAccess> ReadAsync(AuthenticatedSession actor, CancellationToken ct, bool requireVerifiedEmail = true) => throw new NotSupportedException();
        private sealed class Transaction(Harness h) : IIdentityTransaction
        {
            public Task CommitAsync(CancellationToken ct) { h.Commits++; return Task.CompletedTask; }
            public ValueTask DisposeAsync() { h.Disposals++; return ValueTask.CompletedTask; }
        }
    }
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
}
