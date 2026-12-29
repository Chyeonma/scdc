import { test, expect } from '@playwright/test';

test('boots standalone without login, paginates 65 messages, and shows edited/deleted/unavailable states', async ({ page }) => {
  await page.goto('/');
  await expect(page.getByText('Dữ liệu giả · E4-02', { exact: true })).toBeVisible();
  await expect(page.getByLabel('Đăng nhập')).toHaveCount(0);

  const chat = page.locator('.community-channel-chat');
  await expect(chat.locator('.channel-chat-message')).toHaveCount(50);
  await expect(chat.getByText('Đã sửa', { exact: true })).toBeVisible();
  await expect(chat.getByText('Tin nhắn đã bị xóa.', { exact: true })).toBeVisible();

  await chat.getByRole('button', { name: 'Tải tin cũ hơn', exact: true }).click();
  await expect(chat.locator('.channel-chat-message')).toHaveCount(65);
  await expect(chat.getByText('(Tài khoản không khả dụng)', { exact: true })).toBeVisible();
  await expect(chat.getByText('Tin kiểm tra Unicode tiếng Việt và emoji gia đình 👨‍👩‍👧‍👦', { exact: true })).toBeVisible();
});

test('covers slow sending, fail_once_503 manual retry idempotency, conflict_409 discard, and history error recovery', async ({ page }) => {
  await page.goto('/');
  const chat = page.locator('.community-channel-chat');
  const scenarioSelect = page.getByLabel('Kịch bản gửi tin', { exact: true });
  const composer = chat.getByLabel('Nội dung tin nhắn phòng', { exact: true });
  await expect(chat.locator('.channel-chat-message')).toHaveCount(50);

  // Slow send shows "Đang gửi…" and disables composer until confirmed
  await scenarioSelect.selectOption('slow');
  await composer.fill('Tin gửi mạng chậm E4-02');
  await chat.getByRole('button', { name: /Gửi/ }).click();
  const sendingRow = chat.locator('.channel-chat-message[data-status="sending"]');
  await expect(sendingRow).toBeVisible();
  await expect(sendingRow.locator('.chat-send-state')).toHaveText('Đang gửi…');
  await expect(composer).toBeDisabled();
  await expect(chat.locator('.channel-chat-message', { hasText: 'Tin gửi mạng chậm E4-02' })).toHaveAttribute('data-status', 'sent');

  // fail_once_503 fails once, explicit Thử gửi lại succeeds with single row
  await scenarioSelect.selectOption('fail_once_503');
  await composer.fill('Tin lỗi 503 thử lại');
  await chat.getByRole('button', { name: /Gửi/ }).click();
  const failedRow = chat.locator('.channel-chat-message[data-status="error"]');
  await expect(failedRow).toBeVisible();
  await expect(failedRow.locator('.chat-send-state')).toContainText('Gửi chưa xác nhận');
  await failedRow.getByRole('button', { name: 'Thử gửi lại', exact: true }).click();
  await expect(chat.locator('.channel-chat-message', { hasText: 'Tin lỗi 503 thử lại' })).toHaveCount(1);
  await expect(chat.locator('.channel-chat-message', { hasText: 'Tin lỗi 503 thử lại' })).toHaveAttribute('data-status', 'sent');

  // conflict_409 hides retry button and lets user discard
  await scenarioSelect.selectOption('conflict_409');
  await composer.fill('Tin xung đột 409');
  await chat.getByRole('button', { name: /Gửi/ }).click();
  const conflictRow = chat.locator('.channel-chat-message[data-status="error"]');
  await expect(conflictRow).toBeVisible();
  await expect(conflictRow.getByRole('button', { name: 'Thử gửi lại', exact: true })).toHaveCount(0);
  await conflictRow.getByRole('button', { name: 'Bỏ tin lỗi', exact: true }).click();
  await expect(chat.locator('.channel-chat-message[data-status="error"]')).toHaveCount(0);

  // History load failure and recovery (fresh latest page loads 50 newest items, including the 2 sent messages)
  await page.getByRole('button', { name: 'Lỗi tải lịch sử', exact: true }).click();
  await expect(chat.getByRole('alert')).toContainText('Không tải được lịch sử');
  await chat.getByRole('button', { name: 'Thử tải lại', exact: true }).click();
  await expect(chat.locator('.channel-chat-message')).toHaveCount(50);
  await expect(chat.getByText('Tin gửi mạng chậm E4-02', { exact: true })).toBeVisible();
  await expect(chat.getByText('Tin lỗi 503 thử lại', { exact: true })).toBeVisible();
});

test('supports author edit/delete, incoming message simulation, room states, live revoke/delete, reset, and mobile layout', async ({ page }) => {
  await page.goto('/');
  const chat = page.locator('.community-channel-chat');
  await expect(chat.locator('.channel-chat-message')).toHaveCount(50);

  // Edit own message #62
  const ownRow = chat.locator('.channel-chat-message', { hasText: 'Đây là tin của bạn — mở menu để thử Sửa hoặc Xóa.' });
  await ownRow.getByRole('button', { name: 'Tùy chọn tin nhắn', exact: true }).click();
  await ownRow.getByRole('button', { name: 'Sửa', exact: true }).click();
  await ownRow.getByLabel('Sửa nội dung tin nhắn', { exact: true }).fill('Tin đã sửa trực tiếp trên mock E4-02');
  await ownRow.getByRole('button', { name: 'Lưu thay đổi', exact: true }).click();
  await expect(chat.getByText('Tin đã sửa trực tiếp trên mock E4-02', { exact: true })).toBeVisible();

  // Delete edited own message (track by message ID since content becomes tombstone)
  const editedRow = chat.locator('.channel-chat-message', { hasText: 'Tin đã sửa trực tiếp trên mock E4-02' });
  const editedId = await editedRow.getAttribute('data-message-id');
  await editedRow.getByRole('button', { name: 'Tùy chọn tin nhắn', exact: true }).click();
  await editedRow.getByRole('button', { name: 'Xóa', exact: true }).click();
  await editedRow.getByRole('button', { name: 'Xác nhận xóa', exact: true }).click();
  await expect(chat.locator(`.channel-chat-message[data-message-id="${editedId}"]`).getByText('Tin nhắn đã bị xóa.', { exact: true })).toBeVisible();

  // Simulate incoming message
  await page.getByRole('button', { name: 'Nhận tin mẫu', exact: true }).click();
  await expect(chat.getByText('Tin nhắn mô phỏng đến trực tiếp #1 từ Vg.', { exact: true })).toBeVisible();

  // Inspect preconfigured room states
  await page.getByRole('button', { name: 'Mở phòng phong-trong', exact: true }).click();
  await expect(chat.getByRole('heading', { name: 'Chưa có tin nhắn trong #phong-trong', exact: true })).toBeVisible();

  await page.getByRole('button', { name: 'Mở phòng phong-mat-quyen', exact: true }).click();
  await expect(chat.getByRole('heading', { name: 'Không còn quyền xem phòng', exact: true })).toBeVisible();

  await page.getByRole('button', { name: 'Mở phòng phong-bi-xoa', exact: true }).click();
  await expect(chat.getByRole('heading', { name: 'Phòng đã bị xóa', exact: true })).toBeVisible();

  await page.getByRole('button', { name: 'Mở phòng phong-thoai-demo', exact: true }).click();
  await expect(chat.getByText('Phòng thoại không hỗ trợ lịch sử tin nhắn văn bản.', { exact: true })).toBeVisible();

  // Live revoke wipes timeline and composer
  await page.getByRole('button', { name: 'Mở phòng thao-luan-chung', exact: true }).click();
  await chat.getByLabel('Nội dung tin nhắn phòng', { exact: true }).fill('Bản nháp trước khi mất quyền');
  await page.getByRole('button', { name: 'Mô phỏng mất quyền', exact: true }).click();
  await expect(chat.getByRole('heading', { name: 'Không còn quyền xem phòng', exact: true })).toBeVisible();
  await expect(chat.getByLabel('Nội dung tin nhắn phòng', { exact: true })).toHaveCount(0);

  // Reset restores active rooms, then test live delete
  await page.getByRole('button', { name: 'Khôi phục dữ liệu giả', exact: true }).click();
  await expect(chat.locator('.channel-chat-message')).toHaveCount(50);
  await chat.getByLabel('Nội dung tin nhắn phòng', { exact: true }).fill('Bản nháp trước khi xóa phòng');
  await page.getByRole('button', { name: 'Mô phỏng xóa phòng', exact: true }).click();
  await expect(chat.getByRole('heading', { name: 'Phòng đã bị xóa', exact: true })).toBeVisible();
  await expect(chat.getByLabel('Nội dung tin nhắn phòng', { exact: true })).toHaveCount(0);

  // Mobile 390x844 has zero horizontal overflow
  await page.getByRole('button', { name: 'Khôi phục dữ liệu giả', exact: true }).click();
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(chat.locator('.channel-chat-message')).toHaveCount(50);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
});

