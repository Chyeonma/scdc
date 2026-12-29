import { test, expect } from '@playwright/test';

test('voice room flows: empty room, caps, device errors, screen audio strip, and 2-screen limit', async ({ page }) => {
  await page.goto('/');
  await expect(page.getByTestId('media-prototype-workspace')).toBeVisible();

  // Room full (10/10) shows MEDIA-S04 banner.
  await page.getByTestId('room-btn-voice-full').click();
  await expect(page.getByTestId('media-notice-banner')).toContainText('MEDIA-S04 · Phòng đầy');

  // Empty room (0/10) joins cleanly with all sources OFF (DEC-101).
  await page.getByTestId('room-btn-voice-empty').click();
  await expect(page.getByTestId('empty-room-state')).toBeVisible();
  await expect(page.getByTestId('toggle-mic-btn')).toHaveText('Bật Micro');
  await expect(page.getByTestId('toggle-cam-btn')).toHaveText('Bật Camera');
  await expect(page.getByTestId('toggle-screen-btn')).toHaveText('Chia sẻ màn hình');

  // Toggle mic, swap device, simulate permission denied, then unplug.
  await page.getByTestId('toggle-mic-btn').click();
  await expect(page.getByTestId('toggle-mic-btn')).toHaveText('Tắt hẳn Micro');
  await page.getByLabel('Chọn micro').selectOption('sim-mic-2');
  await page.getByRole('button', { name: 'Từ chối quyền thiết bị' }).click();
  await expect(page.getByTestId('media-notice-banner')).toContainText('NotAllowedError');
  await page.getByRole('button', { name: 'Rút micro đang phát' }).click();
  await expect(page.getByTestId('toggle-mic-btn')).toHaveText('Bật Micro');
  await expect(page.getByTestId('media-notice-banner')).toContainText('Thiết bị đã bị rút');

  // Join room with 2/2 screens active -> screen share blocked with MEDIA-S05.
  await page.getByRole('button', { name: 'Rời phòng / Kết thúc' }).click();
  await page.getByTestId('room-btn-voice-screens-2').click();
  await page.getByTestId('toggle-screen-btn').click();
  await expect(page.getByTestId('media-notice-banner')).toContainText('MEDIA-S05 · Đủ 2 màn hình chia sẻ');

  // Release 1 remote screen, share with audio -> stripped notice per DEC-102, switch primary viewer.
  await page.getByRole('button', { name: 'Dừng 1 màn hình người khác' }).click();
  await page.getByRole('button', { name: 'Chia sẻ kèm audio (DEC-102)' }).click();
  await expect(page.getByTestId('media-notice-banner')).toContainText('DEC-102 · Đã dừng âm thanh màn hình');
  await expect(page.getByTestId('primary-screen-viewer')).toContainText('2/2 màn hình');
  await page.getByRole('button', { name: /Thái/ }).first().click();
  await expect(page.getByTestId('primary-screen-viewer')).toContainText('Thái');
});

test('reconnect keeps 30s deadline across heartbeat and revocation stops sources within 5s', async ({ page }) => {
  await page.goto('/');
  await page.getByTestId('room-btn-voice-general').click();
  await page.getByTestId('toggle-mic-btn').click();
  await page.getByTestId('toggle-cam-btn').click();
  const initialMeta = await page.getByTestId('participation-meta').textContent();

  // Disconnect -> MEDIA-S03 banner -> heartbeat -> resume at 29s keeps participation ID.
  await page.getByRole('button', { name: 'Mô phỏng mất mạng (30s)' }).click();
  await expect(page.getByTestId('reconnecting-banner')).toBeVisible();
  await page.getByRole('button', { name: 'Thử Heartbeat' }).click();
  await page.getByRole('button', { name: 'Có mạng ở giây 29' }).click();
  await expect(page.getByTestId('reconnecting-banner')).toBeHidden();
  const resumedMeta = await page.getByTestId('participation-meta').textContent();
  expect(resumedMeta).toContain('epoch 2');
  expect(initialMeta?.split('·')[0]).toEqual(resumedMeta?.split('·')[0]);

  // Disconnect again and expire at 30s.
  await page.getByRole('button', { name: 'Mô phỏng mất mạng (30s)' }).click();
  await page.getByRole('button', { name: 'Quá hạn 30 giây' }).click();
  await expect(page.getByTestId('media-notice-banner')).toContainText('Hết hạn kết nối lại (30 giây)');

  // Rejoin and test access_revoked & channel_deleted.
  await page.getByTestId('room-btn-voice-general').click();
  await page.getByTestId('toggle-mic-btn').click();
  await page.getByRole('button', { name: 'Mất quyền xem phòng' }).click();
  await expect(page.getByTestId('media-notice-banner')).toContainText('Mất quyền xem phòng');
  await expect(page.getByTestId('media-notice-banner')).toContainText('ngưỡng DEC-099');

  await page.getByTestId('room-btn-voice-general').click();
  await page.getByRole('button', { name: 'Xóa phòng' }).click();
  await expect(page.getByTestId('room-btn-voice-general')).toBeDisabled();
  await expect(page.getByTestId('media-notice-banner')).toContainText('Phòng thoại đã bị xóa');
});

test('two-tab BroadcastChannel direct call race respects first-accept-wins and uses zero localStorage', async ({ context }) => {
  const tab1 = await context.newPage();
  const tab2 = await context.newPage();
  await Promise.all([tab1.goto('/'), tab2.goto('/')]);
  await Promise.all([
    expect(tab1.getByTestId('media-prototype-workspace')).toBeVisible(),
    expect(tab2.getByTestId('media-prototype-workspace')).toBeVisible(),
  ]);

  // Trigger incoming call on tab1 -> BroadcastChannel rings tab2 too.
  await tab1.getByTestId('simulate-incoming-call').click();
  await expect(tab1.getByTestId('incoming-call-card')).toBeVisible();
  await expect(tab2.getByTestId('incoming-call-card')).toBeVisible();

  // Tab1 accepts first -> Tab1 enters active call, Tab2 dismisses ringing and blocks takeover.
  await tab1.getByTestId('accept-call-btn').click();
  await expect(tab1.getByTestId('media-stage')).toContainText('MEDIA-S02 · Gọi riêng với Vg');
  await expect(tab2.getByTestId('incoming-call-card')).toBeHidden();
  await expect(tab2.getByTestId('media-notice-banner')).toContainText('Đã được nhận ở tab khác (DEC-100)');

  await tab2.getByTestId('room-btn-voice-empty').click();
  await expect(tab2.getByTestId('media-notice-banner')).toContainText('MEDIA-S04 · Đang bận ở tab khác');

  // Verify zero persistent storage used (RAM only).
  const [ls1, ls2] = await Promise.all([
    tab1.evaluate(() => window.localStorage.length),
    tab2.evaluate(() => window.localStorage.length),
  ]);
  expect(ls1).toBe(0);
  expect(ls2).toBe(0);
});

