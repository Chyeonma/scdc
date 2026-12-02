using Microsoft.EntityFrameworkCore;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Application;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Infrastructure.Persistence;

internal sealed partial class MessagingData
{
    public Task<ChatSpace?> ReadConversationSpaceAsync(Guid space, bool tracked, CancellationToken token) => MessagingPersistenceErrors.RunAsync(() =>
        (tracked ? db.Spaces : db.Spaces.AsNoTracking()).SingleOrDefaultAsync(s => s.Id == space
            && (s.SpaceType == 1 || s.SpaceType == 2) && s.Status != 3 && s.DeletedAt == null, token));
    public Task<bool> HasGroupAsync(Guid space, CancellationToken token) => MessagingPersistenceErrors.RunAsync(() =>
        db.GroupConversations.AsNoTracking().AnyAsync(g => g.SpaceId == space, token));
    public Task<Guid?> ReadMessageAuthorAsync(Guid space, Guid message, CancellationToken token) => MessagingPersistenceErrors.RunAsync(() =>
        db.Messages.AsNoTracking().Where(m => m.Id == message && m.SpaceId == space && m.MessageType == 1).Select(m => (Guid?)m.AuthorUserId).SingleOrDefaultAsync(token));
    public Task<TextMessage?> ReadMessageAsync(Guid space, Guid message, CancellationToken token) => MessagingPersistenceErrors.RunAsync(() =>
        db.Messages.AsNoTracking().SingleOrDefaultAsync(m => m.Id == message && m.SpaceId == space && m.MessageType == 1, token));
    public Task EnsureAccessAsync(IdentityPermit permit, CancellationToken token) => MessagingPersistenceErrors.RunAsync(async () =>
    { await access.EnsureAsync(db, permit, token); return true; });
}
