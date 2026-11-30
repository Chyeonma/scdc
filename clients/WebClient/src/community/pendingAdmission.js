import { DraftStorageError } from './pendingCreate.js';
const prefix = 'scdc.community.admission.v1.';
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;
function clean(body, kind) {
  if (!body || !uuid.test(body.clientOperationId)) throw new Error('Invalid operation');
  if (kind === 'link') {
    if (![null, 3600, 86400, 604800].includes(body.expiresInSeconds)
      || body.maxUses !== null && (!Number.isInteger(body.maxUses) || body.maxUses < 1 || body.maxUses > 2147483647)) throw new Error('Invalid link');
    return { clientOperationId: body.clientOperationId, expiresInSeconds: body.expiresInSeconds, maxUses: body.maxUses };
  }
  if (kind !== 'member' || !/^[0-9a-f-]{36}$/i.test(body.recipientUserId || '')) throw new Error('Invalid recipient');
  return { clientOperationId: body.clientOperationId, recipientUserId: body.recipientUserId };
}
const key = (actor, server, kind) => `${prefix}${actor}.${server}.${kind}`;
export function readPendingAdmission(storage, actor, server, kind) {
  try {
    const value = storage.getItem(key(actor, server, kind));
    return value ? clean(JSON.parse(value), kind) : null;
  } catch { throw new DraftStorageError('Không đọc được yêu cầu lời mời đang lưu. Hãy kiểm tra danh sách trước khi tạo mới.'); }
}
export function savePendingAdmission(storage, actor, server, kind, body) {
  try {
    // Whitelist metadata. Token and invite URL must never enter browser storage.
    const value = JSON.stringify(clean(body, kind));
    storage.setItem(key(actor, server, kind), value);
    if (storage.getItem(key(actor, server, kind)) !== value) throw new Error('Not retained');
  } catch { throw new DraftStorageError(); }
}
export function clearPendingAdmission(storage, actor, server, kind) {
  try { storage.removeItem(key(actor, server, kind)); } catch { throw new DraftStorageError(); }
}
