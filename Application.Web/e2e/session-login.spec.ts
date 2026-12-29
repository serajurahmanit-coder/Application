import { expect, test } from '@playwright/test';

test('session popup cancels safely and Stay login confirms replacement on desktop and mobile', async ({
  page,
}) => {
  const errors: string[] = [];
  page.on('pageerror', (error) => errors.push(error.message));
  const password = 'A-long-private-passphrase!';
  let loginRequests = 0;
  await page.route('**/api/auth/login', async (route) => {
    loginRequests++;
    const request = route.request().postDataJSON();
    if (!request.replaceExistingSessions) {
      expect(request).toEqual({ userId: 'alex', password });
      await route.fulfill({
        status: 409,
        json: { code: 'alreadyLoggedIn', title: 'You are already logged in on another device.' },
      });
      return;
    }
    expect(request).toEqual({ userId: 'alex', password, replaceExistingSessions: true });
    await route.fulfill({
      json: {
        accessToken: 'replacement-token',
        accessTokenExpiresAt: new Date(Date.now() + 300000).toISOString(),
        refreshToken: 'replacement-refresh',
        refreshTokenExpiresAt: new Date(Date.now() + 86400000).toISOString(),
        tokenType: 'Bearer',
      },
    });
  });
  await page.route('**/api/auth/me', (route) =>
    route.fulfill({ json: { id: '1', userId: 'alex', roles: ['User'] } }),
  );
  await page.route('**/core/WeatherForecast', (route) => route.fulfill({ json: [] }));
  await page.goto('/login');
  await page.getByLabel('Email or user ID', { exact: true }).fill('alex');
  await page.getByLabel('Password', { exact: true }).fill(password);
  const submit = page.getByRole('button', { name: 'Sign in to Workspace' });
  const dialog = page.getByRole('dialog', { name: 'Already signed in' });
  await submit.click();
  await expect(dialog).toBeVisible();
  await expect(dialog).toContainText('You are already logged in on another device.');
  await expect(page.getByRole('alert')).toHaveCount(0);
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(dialog.getByRole('button', { name: 'Stay login' })).toBeFocused();
  await page.keyboard.press('Shift+Tab');
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  expect(
    await page.locator('#userId').evaluate((element) => {
      element.focus();
      return document.activeElement === element;
    }),
  ).toBe(false);
  expect(await dialog.evaluate((element) => element.scrollWidth <= element.clientWidth)).toBe(true);
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(dialog).not.toBeVisible();
  await expect(submit).toBeFocused();
  await expect(page).toHaveURL(/\/login$/);
  expect(loginRequests).toBe(1);
  await submit.click();
  await expect(dialog).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(dialog).not.toBeVisible();
  await expect(page).toHaveURL(/\/login$/);
  expect(loginRequests).toBe(2);
  await submit.click();
  await expect(dialog).toBeVisible();
  await dialog.getByRole('button', { name: 'Stay login' }).click();
  await expect(page).toHaveURL(/\/home$/);
  await expect(page.getByRole('heading', { name: 'Hello, alex.' })).toBeVisible();
  expect(loginRequests).toBe(4);
  expect(errors).toEqual([]);
});
