import { api } from '../api.js';

export function getMyServers(actorId, { cursor = null, limit = 20, signal } = {}) {
  const query = new URLSearchParams({ limit: String(limit) });
  if (cursor) query.set('cursor', cursor);
  return api(`/servers?${query}`, { actorId, signal });
}
export function searchServers(actorId, query, { cursor = null, limit = 20, signal } = {}) {
  const params = new URLSearchParams({ q: query, limit: String(limit) });
  if (cursor) params.set('cursor', cursor);
  return api(`/servers/search?${params}`, { actorId, signal });
}
export function getServer(actorId, serverId, signal) {
  return api(`/servers/${encodeURIComponent(serverId)}`, { actorId, signal });
}
export function getOwnMembership(actorId, serverId, signal) {
  return api(`/servers/${encodeURIComponent(serverId)}/membership/me`, { actorId, signal });
}
export function createServer(actorId, body, signal) {
  // A mutation is retried only by an explicit user action with its original key and body.
  return api('/servers', { method: 'POST', body, actorId, signal, retry: false });
}
export function joinServer(actorId, serverId, signal) {
  return api(`/servers/${encodeURIComponent(serverId)}/join`, { method: 'POST', actorId, signal, retry: false });
}
export function getRoles(actorId, serverId, signal) {
  return api(`/servers/${encodeURIComponent(serverId)}/roles?limit=50`, { actorId, signal });
}
export function getMembers(actorId, serverId, { cursor = null, signal } = {}) {
  const query = new URLSearchParams({ limit: '20' });
  if (cursor) query.set('cursor', cursor);
  return api(`/servers/${encodeURIComponent(serverId)}/members?${query}`, { actorId, signal });
}
export function getMemberRoles(actorId, serverId, userId, signal) {
  return api(`/servers/${encodeURIComponent(serverId)}/members/${encodeURIComponent(userId)}/roles`, { actorId, signal });
}
export function createRole(actorId, serverId, body, signal, actorMembershipId) {
  return api(`/servers/${encodeURIComponent(serverId)}/roles`, { actorId, method: 'POST', body, signal, retry: false, actorMembershipId });
}
export function updateRole(actorId, serverId, roleId, body, signal, actorMembershipId) {
  return api(`/servers/${encodeURIComponent(serverId)}/roles/${encodeURIComponent(roleId)}`, { actorId, method: 'PATCH', body, signal, retry: false, actorMembershipId });
}
export function deleteRole(actorId, serverId, roleId, version, signal, actorMembershipId) {
  const query = new URLSearchParams({ expectedVersion: version });
  return api(`/servers/${encodeURIComponent(serverId)}/roles/${encodeURIComponent(roleId)}?${query}`, { actorId, method: 'DELETE', signal, retry: false, actorMembershipId });
}
export function replaceMemberRoles(actorId, serverId, userId, body, signal, actorMembershipId) {
  return api(`/servers/${encodeURIComponent(serverId)}/members/${encodeURIComponent(userId)}/roles`, { actorId, method: 'PUT', body, signal, retry: false, actorMembershipId });
}
const channelPath = (serverId, channelId = null) => `/servers/${encodeURIComponent(serverId)}/channels${channelId ? `/${encodeURIComponent(channelId)}` : ''}`;
export function getChannels(actorId, serverId, { cursor = null, signal } = {}) {
  const query = new URLSearchParams({ limit: '20' });
  if (cursor) query.set('cursor', cursor);
  return api(`${channelPath(serverId)}?${query}`, { actorId, signal });
}
export function getChannel(actorId, serverId, channelId, signal) {
  return api(channelPath(serverId, channelId), { actorId, signal });
}
export function createChannel(actorId, serverId, body, signal, actorMembershipId) {
  return api(channelPath(serverId), { actorId, method: 'POST', body, signal, retry: false, actorMembershipId });
}
export function getChannelOperation(actorId, serverId, clientOperationId, signal) {
  return api(`/servers/${encodeURIComponent(serverId)}/channel-operations/${encodeURIComponent(clientOperationId)}`, { actorId, signal });
}
export function updateChannel(actorId, serverId, channelId, body, signal, actorMembershipId) {
  return api(channelPath(serverId, channelId), { actorId, method: 'PATCH', body, signal, retry: false, actorMembershipId });
}
export function deleteChannel(actorId, serverId, channelId, expectedVersion, signal, actorMembershipId) {
  return api(`${channelPath(serverId, channelId)}?${new URLSearchParams({ expectedVersion })}`, {
    actorId, method: 'DELETE', signal, retry: false, actorMembershipId, expectedStatus: 204,
  });
}
export function getChannelAccess(actorId, serverId, channelId, signal) {
  return api(`${channelPath(serverId, channelId)}/access`, { actorId, signal });
}
export function replaceChannelAccess(actorId, serverId, channelId, body, signal, actorMembershipId) {
  return api(`${channelPath(serverId, channelId)}/access`, { actorId, method: 'PUT', body, signal, retry: false, actorMembershipId });
}

export function getAccessChange(actorId, serverId, operationId, signal) {
  return api(`/servers/${encodeURIComponent(serverId)}/access-operations/${encodeURIComponent(operationId)}`, { actorId, signal });
}

export function getChannelMessages(actorId, serverId, channelId, { before = null, after = null, through = null, limit = 50, signal } = {}) {
  const query = new URLSearchParams({ limit: String(limit) });
  for (const [key, value] of Object.entries({ before, after, through })) {
    if (value !== null && value !== undefined) query.set(key, value);
  }
  return api(`${channelPath(serverId, channelId)}/messages?${query}`, { actorId, signal });
}

export function sendChannelMessage(actorId, serverId, channelId, clientMessageId, content, { signal, image, confirmed } = {}) {
  // Never automatically retry message POSTs; only explicit user retry reuses clientMessageId.
  return api(`${channelPath(serverId, channelId)}/messages`, {
    actorId,
    method: 'POST',
    body: { clientMessageId, content, image, confirmed },
    signal,
    retry: false,
  });
}

export function editChannelMessage(actorId, serverId, channelId, messageId, content, expectedVersion, { signal, confirmed } = {}) {
  // Never automatically retry message PATCH mutations; reconcile state on uncertain/conflict outcomes.
  return api(`${channelPath(serverId, channelId)}/messages/${encodeURIComponent(messageId)}`, {
    actorId,
    method: 'PATCH',
    body: { content, expectedVersion, confirmed },
    signal,
    retry: false,
  });
}

export function deleteChannelMessage(actorId, serverId, channelId, messageId, expectedVersion, { signal } = {}) {
  const query = new URLSearchParams({ expectedVersion: String(expectedVersion) });
  return api(`${channelPath(serverId, channelId)}/messages/${encodeURIComponent(messageId)}?${query}`, {
    actorId,
    method: 'DELETE',
    signal,
    retry: false,
  });
}
