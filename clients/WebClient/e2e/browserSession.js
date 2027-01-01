export const sessionMetadataKey = 'scdc.chat.session.meta.v1';
export const cookieTransport = { 'X-SCDC-Token-Transport': 'cookie' };

export async function enterBrowserSession(page, session, route = '/') {
  await page.goto('/healthz');
  const url = new URL(page.url());
  const claims = JSON.parse(Buffer.from(session.accessToken.split('.')[1], 'base64url').toString('utf8'));
  const context = page.context();
  const cookies = await context.cookies(new URL('/api/v1/auth/refresh', url).href);
  const meta = await page.evaluate(key => JSON.parse(localStorage.getItem(key)), sessionMetadataKey);
  if (meta?.sid !== claims.sid || !cookies.some(cookie => cookie.name === 'scdc_refresh_token')) {
    await context.addCookies([{
      name: 'scdc_refresh_token',
      value: session.refreshToken,
      domain: url.hostname,
      path: '/api/v1/auth',
      httpOnly: true,
      sameSite: 'Strict',
      secure: url.protocol === 'https:',
    }]);
    await page.evaluate(({ key, metadata }) => localStorage.setItem(key, JSON.stringify(metadata)), {
      key: sessionMetadataKey,
      metadata: { active: true, userId: session.user.id, sid: claims.sid, revision: Date.now() },
    });
  }
  await page.goto(route);
}
