import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';
import { THEME_PRESETS } from '../src/theme/palette.js';
import { enterBrowserSession, sessionMetadataKey } from './browserSession.js';

const password = 'SlateFocus!Test2026';
const headers = user => ({ Authorization: `Bearer ${user.session.accessToken}` });
async function account(request) {
  const username = 'sl_' + randomUUID().replaceAll('-', '').slice(0, 16);
  const registered = await request.post('/api/v1/auth/register', { data: { username, displayName: username, email: `${username}@example.test`, password } });
  expect(registered.status()).toBe(201);
  expect((await request.post('/api/v1/auth/verify-email', { data: { token: (await registered.json()).developmentVerificationToken } })).status()).toBe(204);
  const loggedIn = await request.post('/api/v1/auth/login', { data: { login: username, password } });
  expect(loggedIn.status()).toBe(200);
  return { username, session: await loggedIn.json() };
}
async function enter(page, user) {
  await enterBrowserSession(page, user.session);
  await expect(page.getByRole('heading', { name: 'Cộng đồng của tôi', exact: true })).toBeVisible();
}
async function settings(page) {
  await page.getByRole('button', { name: /^(Cài đặt|Cài đặt tài khoản)$/ }).click();
  return page.getByRole('dialog', { name: 'Cài đặt tài khoản', exact: true });
}
async function colour(dialog, label, value) {
  await dialog.getByLabel(label, { exact: true }).evaluate((element, value) => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(element, value);
    element.dispatchEvent(new Event('input', { bubbles: true }));
    element.dispatchEvent(new Event('change', { bubbles: true }));
  }, value);
}
async function appearance(page) {
  const dialog = await settings(page);
  await dialog.getByRole('button', { name: 'Giao diện' }).click();
  return dialog;
}
async function choosePreset(page, number) {
  const preset = THEME_PRESETS.find(item => item.number === number);
  const dialog = await appearance(page);
  await dialog.getByRole('radio', { name: preset.name, exact: true }).check();
  await expect(page.locator('html')).toHaveAttribute('data-theme', preset.id);
  await dialog.getByRole('button', { name: 'Đóng cài đặt', exact: true }).click();
  return preset;
}
const rgb = hex => 'rgb(' + [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16)).join(', ') + ')';
async function channelVisible(page, name) {
  const heading = page.getByRole('heading', { name, exact: true }).last();
  const failure = page.getByRole('alert').filter({ has: page.getByRole('heading', { name: 'Không tải được phòng', exact: true }) });
  for (let attempt = 0; attempt < 3; attempt++) {
    await expect(heading.or(failure)).toBeVisible({ timeout: 15000 });
    if (await heading.isVisible()) return;
    // A channel mutation may commit before the following short-budget access read aborts.
    // Re-read channels/access via the existing UI; never re-submit the mutation.
    console.log('Channel saved; recovering a transient access read with the read-only reload control');
    await page.getByRole('button', { name: 'Tải lại phòng và quyền', exact: true }).click();
  }
  await expect(heading).toBeVisible();
}
async function send(page, content) {
  const composer = page.getByRole('textbox', { name: 'Nội dung tin nhắn', exact: true });
  await expect(composer).toBeEnabled(); await composer.fill(content); await composer.press('Enter');
  const row = page.locator('.dm-text-message').filter({ has: page.locator('.dm-text-content', { hasText: content }) });
  // Exercise the existing explicit retry control; it retains clientMessageId.
  // A cold local DB may abort its short fenced transaction. Never create a new message to retry.
  for (let attempt = 0; attempt < 3; attempt++) {
    await expect(row).toHaveAttribute('data-status', /^(sent|error)$/, { timeout: 20000 });
    if (await row.getAttribute('data-status') === 'sent') return;
    await row.getByRole('button', { name: 'Thử gửi lại', exact: true }).click();
  }
  await expect(row).toHaveAttribute('data-status', 'sent', { timeout: 20000 });
}
const message = (page, text) => page.locator('[data-message-id]').filter({ has: page.locator('.dm-text-content', { hasText: text }) });
async function pair(browser, request) {
  const owner = await account(request), peer = await account(request);
  for (const user of [owner, peer]) await expect.poll(async () => (await request.get('/api/v1/direct-conversations?limit=20', { headers: headers(user) })).status(), { timeout: 20000 }).toBe(200);
  let response = await request.post('/api/v1/direct-conversations', { headers: headers(owner), data: { peerUserId: peer.session.user.id } });
  if (response.status() === 503) {
    const list = await request.get('/api/v1/direct-conversations?limit=20', { headers: headers(owner) });
    expect(list.status()).toBe(200);
    const existing = (await list.json()).items.find(item => item.participants.some(person => person.id === peer.session.user.id));
    if (!existing) response = await request.post('/api/v1/direct-conversations', { headers: headers(owner), data: { peerUserId: peer.session.user.id } });
    else response = { status: () => 200 };
  }
  expect(response.status()).toBe(200);
  const contexts = await Promise.all([owner, peer].map(() => browser.newContext({ baseURL: test.info().project.use.baseURL, viewport: test.info().project.use.viewport })));
  const [a, b] = await Promise.all(contexts.map(context => context.newPage()));
  for (const [page, user] of [[a, owner], [b, peer]]) {
    await enter(page, user);
    await page.getByRole('button', { name: 'Tin nhắn trực tiếp', exact: true }).click();
    await page.locator('.dm-list .dm-item').first().click();
    await expect(page.getByRole('textbox', { name: 'Nội dung tin nhắn', exact: true })).toBeEnabled();
    await expect(page.locator('.dm-connection-state')).toHaveAttribute('data-state', 'online', { timeout: 20000 });
  }
  return { a, b, owner, peer, close: () => Promise.all(contexts.map(context => context.close())) };
}

test('real login, Slate palette, live colour editing, persistence, reset and keyboard dialog', async ({ page, request }) => {
  const user = await account(request);
  await page.goto('/');
  await page.locator('input[name=login]').fill(user.username);
  await page.locator('input[name=password]').fill(password);
  await page.locator('.auth-form').getByRole('button', { name: 'Đăng nhập', exact: true }).click();
  await expect(page.locator('html')).toHaveCSS('--theme-canvas', '#121923');
  let dialog = await settings(page);
  await dialog.getByRole('button', { name: 'Giao diện' }).click();
  await expect(dialog.getByRole('heading', { name: '07 · Slate Focus' })).toBeVisible();
  await colour(dialog, 'Tin nhắn gửi', '#c19af5');
  await expect(dialog.locator('.appearance-preview__outgoing')).toHaveCSS('background-color', 'rgb(193, 154, 245)');
  await expect(dialog.getByRole('status')).toContainText('Đã lưu màu tùy chỉnh.');
  await page.reload(); dialog = await settings(page);
  await dialog.getByRole('button', { name: 'Giao diện' }).click();
  await expect(dialog.getByLabel('Tin nhắn gửi', { exact: true })).toHaveValue('#c19af5');
  await dialog.getByRole('button', { name: 'Khôi phục màu mẫu 07' }).click();
  await expect(dialog.locator('.appearance-preview__outgoing')).toHaveCSS('background-color', 'rgb(118, 193, 246)');
  const first = dialog.getByRole('button', { name: 'Hồ sơ của tôi' });
  await first.focus(); await page.keyboard.press('Shift+Tab');
  await expect(dialog.getByRole('button', { name: 'Khôi phục màu mẫu 07' })).toBeFocused();
  await page.keyboard.press('Escape'); await expect(dialog).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Cài đặt tài khoản', exact: true })).toBeFocused();
});

test('blocked appearance storage keeps live controls usable without breaking authentication', async ({ page, request }) => {
  const user = await account(request);
  await page.addInitScript(() => {
    const write = Storage.prototype.setItem;
    Storage.prototype.setItem = function (key, value) {
      if (key === 'scdc.appearance.v1') throw new DOMException('Blocked', 'SecurityError');
      return write.call(this, key, value);
    };
  });
  await enter(page, user); const dialog = await settings(page);
  await dialog.getByRole('button', { name: 'Giao diện' }).click();
  await colour(dialog, 'Tin nhắn gửi', '#c19af5');
  await expect(dialog.locator('.appearance-preview__outgoing')).toHaveCSS('background-color', 'rgb(193, 154, 245)');
  await expect(dialog.getByRole('status')).toContainText('chưa lưu được');
  await dialog.getByRole('radio', { name: '09 · Matrix Threads', exact: true }).check();
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'matrix-threads');
  await expect(dialog.getByRole('status')).toContainText('chưa lưu được');
  await dialog.getByRole('button', { name: 'Đóng cài đặt', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Cộng đồng của tôi', exact: true })).toBeVisible();
});

test('DM sends and receives real messages, uses Slate bubbles, edits, replies, deletes and reloads', async ({ browser, request }) => {
  const fixture = await pair(browser, request); const { a, b } = fixture;
  try {
    const original = 'Slate direct ' + randomUUID(), edited = original + ' updated';
    await send(a, original); await expect(message(b, original)).toHaveCount(1);
    await expect(message(a, original).locator('.dm-text-content')).toHaveCSS('background-color', 'rgb(118, 193, 246)');
    await expect(message(b, original).locator('.dm-text-content')).toHaveCSS('background-color', 'rgb(47, 58, 73)');
    await message(a, original).getByRole('button', { name: 'Tùy chọn tin nhắn', exact: true }).click();
    await message(a, original).getByRole('button', { name: 'Sửa', exact: true }).click();
    await a.getByRole('textbox', { name: 'Sửa nội dung tin nhắn' }).fill(edited);
    await choosePreset(a, '03'); // Changing colours must retain an in-progress message edit.
    await expect(a.getByRole('textbox', { name: 'Sửa nội dung tin nhắn' })).toHaveValue(edited);
    await message(a, original).getByRole('button', { name: 'Lưu thay đổi', exact: true }).click();
    await expect(message(b, edited)).toHaveCount(1);
    await message(b, edited).locator('.chat-message-body').hover();
    await message(b, edited).getByRole('button', { name: 'Trả lời', exact: true }).click();
    const reply = 'Reply ' + randomUUID(); await send(b, reply);
    await expect(message(a, reply).locator('.chat-reply-preview')).toContainText(edited);
    await choosePreset(a, '09');
    await message(a, edited).getByRole('button', { name: 'Tùy chọn tin nhắn', exact: true }).click();
    await message(a, edited).getByRole('button', { name: 'Xóa', exact: true }).click();
    await a.getByRole('alertdialog', { name: 'Xác nhận xóa tin nhắn' }).getByRole('button', { name: 'Xác nhận xóa', exact: true }).click();
    await expect(b.locator('.dm-text-content.is-deleted')).toHaveCount(1);
    await a.reload(); await expect(message(a, reply)).toHaveCount(1);
    await a.screenshot({ path: '../../artifacts/theme/slate-dm.png' });
  } finally { await fixture.close(); }
});

test('group creation, real group messages, likes and replies keep the same palette', async ({ browser, request }) => {
  const fixture = await pair(browser, request); const { a, b, peer } = fixture; const third = await account(request);
  try {
    await choosePreset(a, '02');
    await a.getByRole('button', { name: 'Chat nhóm', exact: true }).click();
    await a.getByRole('button', { name: 'Tạo nhóm chat', exact: true }).click();
    const dialog = a.getByRole('dialog');
    await dialog.getByLabel('Tên nhóm', { exact: true }).fill('Slate review group');
    for (const user of [peer, third]) {
      await dialog.getByRole('textbox', { name: 'Tên tài khoản hoặc tên hiển thị' }).fill(user.username);
      await dialog.locator('.dm-search__result').filter({ hasText: user.username }).click();
    }
    await dialog.getByRole('button', { name: 'Tạo nhóm', exact: true }).click();
    await expect(a.getByRole('heading', { name: 'Slate review group', exact: true })).toBeVisible();
    await expect(a.getByRole('button', { name: 'Gọi thoại / video' })).toHaveCount(0);
    await b.getByRole('button', { name: 'Chat nhóm', exact: true }).click();
    await b.locator('.dm-item').filter({ hasText: 'Slate review group' }).click();
    for (const page of [a, b]) await expect(page.locator('.dm-connection-state')).toHaveAttribute('data-state', 'online', { timeout: 20000 });
    const content = 'Group ' + randomUUID(); await send(a, content);
    await expect(message(b, content)).toHaveCount(1);
    await message(b, content).getByRole('button', { name: 'Thả cảm xúc', exact: true }).click();
    await message(b, content).getByRole('button', { name: 'Thích', exact: true }).click();
    await expect(message(a, content).getByLabel('Thích, 1 lượt')).toBeVisible();
    await choosePreset(a, '04');
    await message(b, content).locator('.chat-message-body').hover();
    await message(b, content).getByRole('button', { name: 'Trả lời', exact: true }).click();
    const reply = 'Group reply ' + randomUUID(); await send(b, reply);
    await expect(message(a, reply).locator('.chat-reply-preview')).toContainText(content);
    await a.screenshot({ path: '../../artifacts/theme/slate-group.png' });
  } finally { await fixture.close(); }
});

test('Community creation, role CRUD and channel creation/edit work through the themed UI', async ({ page, request }) => {
  const user = await account(request); await enter(page, user);
  await choosePreset(page, '05');
  await page.getByRole('button', { name: 'Tạo cộng đồng mới', exact: true }).click();
  const modal = page.getByRole('dialog');
  await modal.getByLabel('Tên cộng đồng').fill('Slate test community');
  await modal.getByLabel('Mô tả (tùy chọn)').fill('A real Community for UI regression');
  await modal.getByLabel('Hiển thị').selectOption('public');
  await modal.getByRole('button', { name: 'Tạo cộng đồng', exact: true }).click();
  for (let attempt = 0; attempt < 3; attempt++) {
    await expect(page.getByRole('heading', { name: 'Slate test community', exact: true }).or(modal.getByRole('alert'))).toBeVisible({ timeout: 20000 });
    if (!await modal.isVisible()) break;
    await modal.getByRole('button', { name: 'Kiểm tra và thử lại', exact: true }).click();
  }
  await expect(page.getByRole('heading', { name: 'Slate test community', exact: true })).toBeVisible();
  await choosePreset(page, '06');
  await page.getByRole('button', { name: 'Quản lý vai trò và thành viên', exact: true }).click();
  await page.getByLabel('Tên vai trò', { exact: true }).fill('Design reviewers');
  await page.getByLabel('Quản lý phòng', { exact: true }).check();
  await page.getByRole('button', { name: 'Tạo vai trò', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Design reviewers', exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Sửa vai trò Design reviewers', exact: true }).click();
  await page.getByLabel('Tên vai trò', { exact: true }).fill('UI reviewers');
  await page.getByRole('button', { name: 'Lưu vai trò', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'UI reviewers', exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Xóa vai trò UI reviewers', exact: true }).click();
  await page.getByRole('button', { name: 'Xác nhận xóa vai trò', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'UI reviewers', exact: true })).toHaveCount(0);
  await page.getByRole('button', { name: '← Chi tiết cộng đồng', exact: true }).click();
  await choosePreset(page, '10');
  await page.getByRole('button', { name: 'Xem phòng cộng đồng', exact: true }).click();
  await page.getByLabel('Tên phòng mới', { exact: true }).fill('slate-review');
  await page.getByLabel('Chủ đề phòng mới', { exact: true }).fill('Theme review');
  await page.getByRole('button', { name: 'Tạo phòng', exact: true }).click();
  await channelVisible(page, 'slate-review');
  await page.getByRole('button', { name: 'Sửa thông tin phòng', exact: true }).click();
  await page.getByLabel('Tên phòng', { exact: true }).fill('slate-feedback');
  await page.getByRole('button', { name: 'Lưu thông tin phòng', exact: true }).click();
  await channelVisible(page, 'slate-feedback');
  await page.screenshot({ path: '../../artifacts/theme/slate-community.png' });
});

test('discovery search and public joining work without changing the palette', async ({ page, request }) => {
  const owner = await account(request), visitor = await account(request);
  const name = 'Slate public ' + randomUUID().slice(0, 8);
  const body = { clientOperationId: randomUUID(), name, description: 'Public community', visibility: 'public' };
  let created = await request.post('/api/v1/servers', { headers: headers(owner), data: body });
  for (let attempt = 0; created.status() === 503 && attempt < 3; attempt++) {
    created = await request.post('/api/v1/servers', { headers: headers(owner), data: body });
  }
  expect([200, 201]).toContain(created.status());
  await enter(page, visitor);
  const preset = await choosePreset(page, '08');
  await page.getByRole('button', { name: 'Khám phá cộng đồng', exact: true }).click();
  await page.getByRole('searchbox', { name: 'Tìm cộng đồng', exact: true }).fill(name);
  await page.getByRole('button', { name: 'Tìm kiếm', exact: true }).click();
  await page.getByRole('button', { name: `Xem ${name}`, exact: true }).click();
  await page.getByRole('button', { name: 'Tham gia cộng đồng', exact: true }).click();
  await expect(page.getByText('Bạn là thành viên.', { exact: true })).toBeVisible();
  await expect(page.locator('html')).toHaveCSS('--theme-canvas', preset.colours.canvas);
});

test('profile, session revocation, password change and logging back in remain functional', async ({ page, request }) => {
  const user = await account(request); await enter(page, user);
  await choosePreset(page, '01');
  const dialog = await settings(page);
  await dialog.getByLabel('Tên hiển thị (Display Name)').fill('Slate Reviewer');
  await dialog.getByLabel('Giới thiệu bản thân (Bio)').fill('Reviewing Slate Focus');
  await dialog.getByRole('button', { name: 'Lưu thay đổi', exact: true }).click();
  await expect(dialog.getByRole('heading', { name: 'Slate Reviewer', exact: true })).toBeVisible();
  await dialog.getByRole('button', { name: 'Phiên đăng nhập' }).click();
  await expect(dialog.getByText('Thiết bị này', { exact: true })).toBeVisible();
  // A second session belongs only to this fixture account.
  const other = await request.post('/api/v1/auth/login', { data: { login: user.username, password } });
  expect(other.status()).toBe(200);
  await dialog.getByRole('button', { name: 'Hồ sơ của tôi' }).click();
  await dialog.getByRole('button', { name: 'Phiên đăng nhập' }).click();
  await dialog.getByRole('button', { name: 'Thu hồi', exact: true }).last().click();
  await expect(dialog.locator('.session-card')).toHaveCount(1, { timeout: 20000 });
  await dialog.getByRole('button', { name: 'Bảo mật & Mật khẩu' }).click();
  await dialog.getByLabel('Mật khẩu hiện tại', { exact: true }).fill(password);
  await dialog.locator('input[name=newPassword]').fill(password + 'New');
  await dialog.locator('input[name=confirmPassword]').fill(password + 'New');
  await dialog.getByRole('button', { name: 'Cập nhật mật khẩu', exact: true }).click();
  await expect(page.locator('input[name=login]')).toBeVisible({ timeout: 20000 });
  await page.locator('input[name=login]').fill(user.username);
  await page.locator('input[name=password]').fill(password + 'New');
  await page.locator('.auth-form').getByRole('button', { name: 'Đăng nhập', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Cài đặt tài khoản', exact: true })).toContainText('Slate Reviewer');
});

test('chat, settings and colour controls stay usable at a narrow viewport', async ({ browser, request }) => {
  const fixture = await pair(browser, request); const { a } = fixture;
  try {
    await a.setViewportSize({ width: 390, height: 844 });
    await send(a, 'Mobile Slate ' + randomUUID());
    expect(await a.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBeTruthy();
    await a.getByRole('button', { name: 'Về danh sách hội thoại', exact: true }).click();
    const dialog = await settings(a);
    await dialog.getByRole('button', { name: 'Giao diện' }).click();
    for (const preset of THEME_PRESETS) {
      await dialog.getByRole('radio', { name: preset.name, exact: true }).check();
      await expect(a.locator('html')).toHaveAttribute('data-theme', preset.id);
      expect(await a.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBeTruthy();
    }
    await expect(dialog.getByLabel('Tin nhắn gửi', { exact: true })).toBeVisible();
    expect(await a.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBeTruthy();
    await a.screenshot({ path: '../../artifacts/theme/slate-mobile.png', fullPage: true });
    await a.keyboard.press('Escape'); await expect(dialog).toHaveCount(0);
  } finally { await fixture.close(); }
});

test('all ten PDF palettes switch live while two people keep messaging and drafts, history and identity survive', async ({ browser, request }) => {
  test.setTimeout(180000);
  const fixture = await pair(browser, request); const { a, b, owner } = fixture;
  const texts = [];
  try {
    for (const preset of THEME_PRESETS) {
      const text = `Palette ${preset.number} ${randomUUID()}`; texts.push(text);
      const composer = a.getByRole('textbox', { name: 'Nội dung tin nhắn', exact: true });
      await composer.fill(text);
      await choosePreset(a, preset.number);
      const art = a.locator('.app-stage > .theme-backdrop .theme-backdrop__art');
      const image = await art.evaluate(async element => {
        const background = getComputedStyle(element).backgroundImage;
        const image = new Image();
        image.src = background.slice(5, -2);
        await image.decode();
        return { width: image.naturalWidth, height: image.naturalHeight, background };
      });
      expect(image.width).toBeGreaterThanOrEqual(1600); expect(image.height).toBeGreaterThanOrEqual(900);
      expect(Math.abs(image.width / image.height - 16 / 9)).toBeLessThan(.01);
      await expect(a.locator('.theme-backdrop').first()).toHaveCSS('pointer-events', 'none');
      await expect(composer).toHaveValue(text);
      await send(a, text);
      await expect(message(b, text)).toHaveCount(1);
      await expect(message(a, text).locator('.dm-text-content')).toHaveCSS('background-color', rgb(preset.colours.outgoing));
      await expect(b.locator('html')).toHaveAttribute('data-theme', 'slate-focus');
      await expect(message(b, text).locator('.dm-text-content')).toHaveCSS('background-color', 'rgb(47, 58, 73)');
      expect(await a.evaluate(key => JSON.parse(localStorage.getItem(key)).userId, sessionMetadataKey)).toBe(owner.session.user.id);
      await a.screenshot({ path: `../../artifacts/theme/palette-${preset.number}-chat.png` });
    }
    await a.reload();
    await expect(a.locator('html')).toHaveAttribute('data-theme', 'cosmos-home');
    for (const text of texts) await expect(message(a, text)).toHaveCount(1);
    await choosePreset(a, '07');
    await send(b, 'Reply after all ten palettes');
    await expect(message(a, 'Reply after all ten palettes')).toHaveCount(1);
  } finally { await fixture.close(); }
});

test('background motion can pause, persists, respects reduced motion and never blocks the composer', async ({ browser, request }) => {
  const fixture = await pair(browser, request); const { a } = fixture;
  try {
    let dialog = await appearance(a);
    const toggle = () => dialog.getByRole('switch', { name: 'Hiệu ứng nền chuyển động', exact: true });
    await expect(toggle()).toBeChecked();
    const art = a.locator('.app-stage > .theme-backdrop .theme-backdrop__art');
    await expect(art).toHaveCSS('animation-name', 'scene-drift');
    await toggle().uncheck();
    await expect(art).toHaveCSS('animation-name', 'none');
    await dialog.getByRole('radio', { name: '09 · Matrix Threads', exact: true }).check();
    await expect(art).toHaveCSS('animation-name', 'none');
    await a.reload();
    const retry = a.getByRole('button', { name: 'Thử lại hội thoại', exact: true });
    await expect(a.locator('.dm-item').first().or(retry)).toBeVisible({ timeout: 20000 });
    if (await retry.isVisible()) await retry.click();
    await a.locator('.dm-list .dm-item').first().click();
    await expect(a.getByRole('textbox', { name: 'Nội dung tin nhắn', exact: true })).toBeEnabled();
    dialog = await appearance(a);
    await expect(toggle()).not.toBeChecked();
    await toggle().check();
    await expect(art).toHaveCSS('animation-name', 'scene-code');
    await a.emulateMedia({ reducedMotion: 'reduce' });
    await expect(art).toHaveCSS('animation-name', 'none');
    await expect(a.locator('.theme-backdrop__light').first()).toHaveCSS('animation-name', 'none');
    await a.emulateMedia({ reducedMotion: 'no-preference' });
    await expect(art).toHaveCSS('animation-name', 'scene-code');
    await dialog.getByRole('button', { name: 'Đóng cài đặt', exact: true }).click();
    const before = await art.evaluate(element => getComputedStyle(element).transform);
    await expect.poll(() => art.evaluate(element => getComputedStyle(element).transform)).not.toBe(before);
    await send(a, 'Background motion does not intercept typing ' + randomUUID());
    const bounds = await a.locator('.app-shell').boundingBox();
    expect(bounds.x).toBeGreaterThan(0); expect(bounds.y).toBeGreaterThan(0);
    expect(await a.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBeTruthy();
  } finally { await fixture.close(); }
});

test('custom colours remain separate per preset, selected preset persists, resets are scoped and tabs sync', async ({ browser, request }) => {
  const user = await account(request);
  const context = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const a = await context.newPage(), b = await context.newPage();
  try {
    await enter(a, user); await enter(b, user);
    let dialog = await appearance(a);
    await expect(dialog.getByRole('radio')).toHaveCount(10);
    await colour(dialog, 'Tin nhắn gửi', '#c19af5');
    await dialog.getByRole('radio', { name: '09 · Matrix Threads', exact: true }).check();
    await expect(dialog.getByLabel('Tin nhắn gửi', { exact: true })).toHaveValue('#176449');
    await colour(dialog, 'Tin nhắn gửi', '#f0bc88');
    await expect(b.locator('html')).toHaveAttribute('data-theme', 'matrix-threads');
    await a.reload(); dialog = await appearance(a);
    await expect(dialog.getByRole('radio', { name: '09 · Matrix Threads', exact: true })).toBeChecked();
    await expect(dialog.getByLabel('Tin nhắn gửi', { exact: true })).toHaveValue('#f0bc88');
    await dialog.getByRole('button', { name: 'Khôi phục màu mẫu 09', exact: true }).click();
    await expect(a.locator('html')).toHaveAttribute('data-theme', 'matrix-threads');
    await expect(dialog.getByLabel('Tin nhắn gửi', { exact: true })).toHaveValue('#176449');
    await dialog.getByRole('radio', { name: '07 · Slate Focus', exact: true }).check();
    await expect(dialog.getByLabel('Tin nhắn gửi', { exact: true })).toHaveValue('#c19af5');
    await dialog.getByRole('button', { name: 'Khôi phục màu mẫu 07', exact: true }).click();
    await expect(dialog.getByLabel('Tin nhắn gửi', { exact: true })).toHaveValue('#76c1f6');
    const radio = dialog.getByRole('radio', { name: '07 · Slate Focus', exact: true });
    await radio.focus(); await a.keyboard.press('ArrowRight');
    await expect(dialog.getByRole('radio', { name: '08 · Eclipse Call', exact: true })).toBeChecked();
    await a.screenshot({ path: '../../artifacts/theme/ten-presets-settings.png', fullPage: true });
    await a.evaluate(() => localStorage.removeItem('scdc.appearance.v1'));
    await expect(b.locator('html')).toHaveAttribute('data-theme', 'slate-focus');
  } finally { await context.close(); }
});
