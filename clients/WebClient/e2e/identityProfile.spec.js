import { randomUUID } from 'node:crypto';
import { test, expect } from '@playwright/test';
import { verifiedAccount, sessionFor, headers, signIn, sessionKey } from './identity/fixtures.js';

async function settings(page, actor) {
  await signIn(page, actor);
  await page.getByRole('button', { name: 'Cài đặt tài khoản', exact: true }).click();
  return page.getByRole('dialog', { name: 'Cài đặt tài khoản' });
}
const profile = (displayName = 'Tên hồ sơ mới') => ({ displayName, bio: 'Giới thiệu riêng', locale: 'en-US', timezone: 'Europe/Paris' });

test('profile edits all supported fields, shows identifiers read-only and reads canonical saved values after reload', async ({ page, request }) => {
  const actor = await verifiedAccount(request);
  let dialog = await settings(page, actor);
  await expect(dialog.getByLabel('Username (chỉ đọc)')).toHaveValue(actor.username);
  await expect(dialog.getByLabel('Email (chỉ đọc)')).toHaveValue(actor.email);
  await expect(dialog.getByLabel('Email (chỉ đọc)')).toHaveJSProperty('readOnly', true);
  await expect(dialog.getByLabel('Username (chỉ đọc)')).toHaveJSProperty('readOnly', true);
  const value = profile('Tên mới 👩‍💻');
  for (const [label, key] of [['Tên hiển thị (Display Name)', 'displayName'], ['Giới thiệu bản thân (Bio)', 'bio'], ['Ngôn ngữ (Locale)', 'locale'], ['Múi giờ (Timezone)', 'timezone']]) {
    await dialog.getByLabel(label).fill('  ' + value[key] + '  ');
  }
  const saved = page.waitForResponse(r => r.url().endsWith('/api/v1/users/me') && r.request().method() === 'PATCH');
  await dialog.getByRole('button', { name: 'Lưu thay đổi' }).click();
  expect((await saved).status()).toBe(200);
  await expect(dialog.getByLabel('Tên hiển thị (Display Name)')).toHaveValue(value.displayName);
  await expect(dialog.getByLabel('Giới thiệu bản thân (Bio)')).toHaveValue(value.bio);
  await expect(dialog.getByLabel('Ngôn ngữ (Locale)')).toHaveValue(value.locale);
  await expect(dialog.getByLabel('Múi giờ (Timezone)')).toHaveValue(value.timezone);
  await page.reload();
  await page.getByRole('button', { name: 'Cài đặt tài khoản', exact: true }).click();
  dialog = page.getByRole('dialog', { name: 'Cài đặt tài khoản' });
  await expect(dialog.getByLabel('Ngôn ngữ (Locale)')).toHaveValue(value.locale);
  await expect(dialog.getByLabel('Múi giờ (Timezone)')).toHaveValue(value.timezone);
  await expect(dialog.getByLabel('Tên hiển thị (Display Name)')).toHaveValue(value.displayName);
});

test('save failure preserves the whole draft and does not automatically repeat PATCH', async ({ page, request }) => {
  const actor = await verifiedAccount(request), dialog = await settings(page, actor);
  await dialog.getByLabel('Tên hiển thị (Display Name)').fill('Bản đang sửa');
  await dialog.getByLabel('Giới thiệu bản thân (Bio)').fill('Chưa lưu');
  await dialog.getByLabel('Ngôn ngữ (Locale)').fill('en-US');
  await dialog.getByLabel('Múi giờ (Timezone)').fill('Europe/Paris');
  let calls = 0;
  await page.route('**/api/v1/users/me', route => {
    if (route.request().method() !== 'PATCH') return route.continue();
    calls++; return route.fulfill({ status: 503, json: { detail: 'Chưa lưu được hồ sơ lúc này.' } });
  });
  await dialog.getByRole('button', { name: 'Lưu thay đổi' }).click();
  await expect(dialog.getByRole('alert')).toContainText('Chưa lưu được');
  await expect(dialog.getByLabel('Tên hiển thị (Display Name)')).toHaveValue('Bản đang sửa');
  await expect(dialog.getByLabel('Giới thiệu bản thân (Bio)')).toHaveValue('Chưa lưu');
  await expect(dialog.getByLabel('Ngôn ngữ (Locale)')).toHaveValue('en-US');
  await expect(dialog.getByLabel('Múi giờ (Timezone)')).toHaveValue('Europe/Paris');
  expect(calls).toBe(1);
  await page.unroute('**/api/v1/users/me');
  const saved = page.waitForResponse(r => r.url().endsWith('/api/v1/users/me') && r.request().method() === 'PATCH');
  await dialog.getByRole('button', { name: 'Lưu thay đổi' }).click(); expect((await saved).status()).toBe(200);
});

test('duplicate display names remain distinguishable and public search/DM/community responses do not expose private profile fields', async ({ request }) => {
  const reader = await verifiedAccount(request), first = await verifiedAccount(request), second = await verifiedAccount(request);
  const a = await sessionFor(request, reader), b = await sessionFor(request, first), c = await sessionFor(request, second);
  const name = 'Tên trùng ' + randomUUID().slice(0, 8);
  for (const auth of [b, c]) expect((await request.patch('/api/v1/users/me', { headers: headers(auth), data: profile(name) })).status()).toBe(200);
  const found = await request.get('/api/v1/users/search?q=' + encodeURIComponent(name), { headers: headers(a) });
  expect(found.status()).toBe(200);
  const matches = (await found.json()).items;
  expect(matches.map(x => x.id).sort()).toEqual([first.id, second.id].sort());
  expect(new Set(matches.map(x => x.username)).size).toBe(2);
  for (const user of matches) { expect(user).not.toHaveProperty('email'); expect(user).not.toHaveProperty('bio'); }
  const conversation = await request.post('/api/v1/direct-conversations', { headers: headers(a), data: { peerUserId: first.id } });
  expect(conversation.status()).toBe(200);
  const space = (await conversation.json()).id;
  const sent = await request.post(`/api/v1/direct-conversations/${space}/messages`, { headers: headers(b), data: { clientMessageId: randomUUID(), content: 'Nội dung công khai trong phạm vi hội thoại' } });
  expect(sent.status()).toBe(200);
  const messages = await request.get(`/api/v1/direct-conversations/${space}/messages`, { headers: headers(a) });
  expect(messages.status()).toBe(200);
  const server = await request.post('/api/v1/servers', { headers: headers(a), data: { clientOperationId: randomUUID(), name: 'Identity privacy ' + randomUUID().slice(0, 8), visibility: 'public' } });
  expect(server.status()).toBe(201);
  const members = await request.get(`/api/v1/servers/${(await server.json()).id}/members`, { headers: headers(a) });
  expect(members.status()).toBe(200);
  for (const result of [await messages.text(), await members.text()]) {
    for (const actor of [reader, first, second]) expect(result).not.toContain(actor.email);
    expect(result).not.toContain('Giới thiệu riêng');
  }
});

test('an injected userId cannot edit another profile and other users cannot fetch private profiles', async ({ request }) => {
  const first = await verifiedAccount(request), second = await verifiedAccount(request);
  const a = await sessionFor(request, first), b = await sessionFor(request, second);
  const edited = await request.patch('/api/v1/users/me', { headers: headers(b), data: { ...profile('Chỉ sửa người gọi'), userId: first.id } });
  expect(edited.status()).toBe(200); expect((await edited.json()).id).toBe(second.id);
  expect((await (await request.get('/api/v1/users/me', { headers: headers(a) })).json()).displayName).toBe(first.displayName);
  expect((await request.get(`/api/v1/users/${first.id}`, { headers: headers(b) })).status()).toBe(404);
});

test('a late profile save cannot populate the UI of a newly signed-in account', async ({ page, request }) => {
  const first = await verifiedAccount(request), second = await verifiedAccount(request);
  const dialog = await settings(page, first), fresh = await sessionFor(request, second);
  let release, started;
  const held = new Promise(resolve => { release = resolve; }), waiting = new Promise(resolve => { started = resolve; });
  await page.route('**/api/v1/users/me', async route => {
    if (route.request().method() !== 'PATCH') return route.continue();
    const response = await route.fetch(); started(); await held; await route.fulfill({ response });
  });
  await dialog.getByLabel('Tên hiển thị (Display Name)').fill('Dữ liệu tài khoản cũ');
  await dialog.getByRole('button', { name: 'Lưu thay đổi' }).click(); await waiting;
  try {
    await page.evaluate(({ key, value }) => { localStorage.setItem(key, JSON.stringify(value)); window.dispatchEvent(new StorageEvent('storage', { key })); }, { key: sessionKey, value: fresh });
    release();
    await page.getByRole('button', { name: 'Cài đặt tài khoản', exact: true }).click();
    await expect(page.getByRole('dialog').getByLabel('Email (chỉ đọc)')).toHaveValue(second.email);
    await expect(page.getByRole('dialog').getByLabel('Tên hiển thị (Display Name)')).toHaveValue(second.displayName);
  } finally { release(); }
});

test('profile fields remain usable on a narrow screen', async ({ page, request }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  const dialog = await settings(page, await verifiedAccount(request));
  await dialog.getByLabel('Ngôn ngữ (Locale)').scrollIntoViewIfNeeded();
  await expect(dialog.getByLabel('Ngôn ngữ (Locale)')).toBeInViewport();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBeTruthy();
});
