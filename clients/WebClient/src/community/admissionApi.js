import { api } from '../api.js';

const serverPath = id => `/servers/${encodeURIComponent(id)}`;
const list = (path, actorId, { cursor, status, signal } = {}) => {
  const query = new URLSearchParams({ limit: '20' });
  if (cursor) query.set('cursor', cursor);
  if (status) query.set('status', status);
  return api(`${path}?${query}`, { actorId, signal });
};
const mutate = (path, actorId, method, body, signal, actorMembershipId) =>
  api(path, { actorId, method, body, signal, actorMembershipId, retry: false });
export const updateServer = (actor, server, body, signal, epoch) => mutate(serverPath(server), actor, 'PATCH', body, signal, epoch);
export const updateJoinMode = (actor, server, body, signal, epoch) => mutate(`${serverPath(server)}/join-mode`, actor, 'PATCH', body, signal, epoch);
export const myJoinRequest = (actorId, server, signal) => api(`${serverPath(server)}/join-requests/me`, { actorId, signal });
export const listJoinRequests = (actor, server, options) => list(`${serverPath(server)}/join-requests`, actor, options);
export const decideJoinRequest = (actor, server, request, decision, signal, epoch) => decision === 'cancel'
  ? mutate(`${serverPath(server)}/join-requests/${request.id}?${new URLSearchParams({ expectedVersion: request.version })}`, actor, 'DELETE', undefined, signal)
  : mutate(`${serverPath(server)}/join-requests/${request.id}/${decision}`, actor, 'POST', { expectedVersion: request.version }, signal, epoch);
export const listInvites = (actor, server, options) => list(`${serverPath(server)}/invites`, actor, options);
export const createInvite = (actor, server, body, signal, epoch) => mutate(`${serverPath(server)}/invites`, actor, 'POST', body, signal, epoch);
export const copyInvite = (actorId, server, invite, signal) => api(`${serverPath(server)}/invites/${invite}/link`, { actorId, signal });
export const revokeInvite = (actor, server, invite, signal, epoch) => mutate(
  `${serverPath(server)}/invites/${invite.id}?${new URLSearchParams({ expectedVersion: invite.version })}`, actor, 'DELETE', undefined, signal, epoch);
export const previewInvite = (actor, token, signal) => mutate('/invites/preview', actor, 'POST', { token }, signal);
export const joinInvite = (actor, token, signal) => mutate('/invites/join', actor, 'POST', { token }, signal);
export const listMemberInvitations = (actor, server, options) => list(server ? `${serverPath(server)}/member-invitations` : '/member-invitations', actor, options);
export const createMemberInvitation = (actor, server, body, signal, epoch) => mutate(`${serverPath(server)}/member-invitations`, actor, 'POST', body, signal, epoch);
export const decideMemberInvitation = (actor, server, invitation, decision, signal, epoch) => decision === 'cancel'
  ? mutate(`${serverPath(server)}/member-invitations/${invitation.id}?${new URLSearchParams({ expectedVersion: invitation.version })}`, actor, 'DELETE', undefined, signal, epoch)
  : mutate(`/member-invitations/${invitation.id}/${decision}`, actor, 'POST', decision === 'reject' ? { expectedVersion: invitation.version } : undefined, signal);

export const admissionStatuses = { pending: 'Đang chờ', approved: 'Đã duyệt', accepted: 'Đã nhận', rejected: 'Đã từ chối', cancelled: 'Đã hủy', expired: 'Đã hết hạn' };
export const admissionReasons = { server_private: 'Cộng đồng đã chuyển sang riêng tư.', joined_elsewhere: 'Đã tham gia bằng cách khác.', reviewer_approved: 'Người quản lý đã duyệt.', reviewer_rejected: 'Người quản lý đã từ chối.', sender_cancelled: 'Người gửi đã hủy.', manager_cancelled: 'Người quản lý đã hủy.', recipient_rejected: 'Người nhận đã từ chối.', recipient_accepted: 'Người nhận đã đồng ý.', expired: 'Lời mời đã hết hạn.' };
export function invitationAvailability(invite, now = Date.now()) {
  if (invite.revokedAt) return 'Đã thu hồi';
  if (invite.expiresAt && Date.parse(invite.expiresAt) <= now) return 'Đã hết hạn';
  if (invite.maxUses !== null && BigInt(invite.useCount) >= BigInt(invite.maxUses)) return 'Đã hết lượt';
  return 'Còn hiệu lực';
}
