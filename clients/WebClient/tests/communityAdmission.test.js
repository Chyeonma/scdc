import assert from 'node:assert/strict';
import test from 'node:test';
import { readInvitationLink } from '../src/community/invitationLink.js';
import { readPendingAdmission, savePendingAdmission, clearPendingAdmission } from '../src/community/pendingAdmission.js';

test('invitation fragments are erased synchronously and invalid or ambiguous input is not retained', () => {
  const token = 'a'.repeat(43);
  for (const [hash, query, expected] of [[`#token=${token}`, '', token], [`#token=${token}&token=${token}`, '', null], ['#token=short', '', null], [`#token=${token}`, '?token=unsafe', null], [`#token=${token}&other=x`, '', null]]) {
    const replaced = [];
    const browser = { location: { pathname: '/invite', hash, search: query }, history: { replaceState: (...args) => replaced.push(args[2]) } };
    assert.deepEqual(readInvitationLink(browser), { token: expected });
    assert.deepEqual(replaced, ['/invite']);
  }
  assert.equal(readInvitationLink({ location: { pathname: '/' } }), null);
});

test('keyed invitation retries survive reload without storing a secret or crossing actor/server/kind', () => {
  const values = new Map();
  const storage = { getItem: key => values.get(key) ?? null, setItem: (key, value) => values.set(key, value), removeItem: key => values.delete(key) };
  const body = { clientOperationId: 'acdcacdc-acdc-4cdc-8cdc-acdcacdcacdc', expiresInSeconds: null, maxUses: null };
  savePendingAdmission(storage, 'actor', 'server', 'link', { ...body, token: 'SECRET', inviteUrl: 'SECRET_URL' });
  assert.deepEqual(readPendingAdmission(storage, 'actor', 'server', 'link'), body);
  assert.ok(!JSON.stringify([...values]).includes('SECRET'));
  assert.equal(readPendingAdmission(storage, 'other', 'server', 'link'), null);
  assert.equal(readPendingAdmission(storage, 'actor', 'other', 'link'), null);
  assert.equal(readPendingAdmission(storage, 'actor', 'server', 'member'), null);
  clearPendingAdmission(storage, 'actor', 'server', 'link');
  assert.equal(readPendingAdmission(storage, 'actor', 'server', 'link'), null);
  for (const maxUses of [0, -1, 1.5, 2147483648]) assert.throws(() => savePendingAdmission(storage, 'actor', 'server', 'link', { ...body, maxUses }));
  assert.throws(() => savePendingAdmission(storage, 'actor', 'server', 'link', { ...body, expiresInSeconds: 60 }));
  assert.throws(() => readPendingAdmission({ getItem: () => '{broken' }, 'actor', 'server', 'link'));
  assert.throws(() => savePendingAdmission({ setItem() {}, getItem: () => null }, 'actor', 'server', 'link', body));
});
