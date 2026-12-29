import { expect, test, type Page } from '@playwright/test';

const password = 'A-long-private-passphrase!';

async function mockLogin(page: Page, roles: string[]): Promise<void> {
  await page.route('**/api/auth/login', (route) =>
    route.fulfill({
      json: {
        accessToken: 'role-test-token',
        accessTokenExpiresAt: new Date(Date.now() + 300000).toISOString(),
        refreshToken: 'role-test-refresh',
        refreshTokenExpiresAt: new Date(Date.now() + 86400000).toISOString(),
        tokenType: 'Bearer',
      },
    }),
  );
  await page.route('**/api/auth/me', (route) =>
    route.fulfill({ json: { id: 'account-id', userId: 'alex', roles } }),
  );
  await page.route('**/api/auth/logout', (route) => route.fulfill({ status: 204 }));
  await page.route('**/core/WeatherForecast', (route) => route.fulfill({ json: [] }));
}

async function signIn(page: Page): Promise<void> {
  await page.goto('/login');
  await page.getByLabel('Email or user ID', { exact: true }).fill('alex');
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in to Workspace' }).click();
}

test('admin has a dedicated responsive dashboard, user directory and activity log', async ({
  page,
}) => {
  const errors: string[] = [];
  page.on('pageerror', (error) => errors.push(error.message));
  await mockLogin(page, ['Admin', 'User']);
  await page.route('**/api/admin/**', async (route) => {
    expect(route.request().headers()['authorization']).toBe('Bearer role-test-token');
    const url = new URL(route.request().url());
    if (url.pathname.endsWith('/summary')) {
      await route.fulfill({
        json: {
          totalAccounts: 25,
          adminAccounts: 2,
          generalAccounts: 23,
          pendingVerification: 3,
          activityLast24Hours: 9,
        },
      });
    } else if (url.pathname.endsWith('/users')) {
      await route.fulfill({
        json: {
          items: [
            {
              id: 'user-id',
              userId: 'member@example.com',
              email: 'member@example.com',
              mobileNumber: '+919876543210',
              roles: ['User'],
              isActive: true,
              emailVerified: true,
              mobileVerified: false,
              isDevelopmentMobileAccount: false,
              verificationPending: false,
              lockoutEnd: null,
            },
          ],
          page: 1,
          pageSize: 20,
          totalCount: 1,
        },
      });
    } else {
      const pageNumber = Number(url.searchParams.get('page'));
      await route.fulfill({
        json: {
          items: [
            {
              id: pageNumber,
              actorId: 'account-id',
              actor: 'alex',
              action: pageNumber === 1 ? 'LoginSucceeded' : 'Logout',
              method: null,
              endpoint: null,
              statusCode: pageNumber === 1 ? 200 : 204,
              occurredAt: '2026-12-02T12:00:00Z',
            },
          ],
          page: pageNumber,
          pageSize: 20,
          totalCount: 21,
        },
      });
    }
  });
  await signIn(page);
  await expect(page).toHaveURL(/\/admin$/);
  await expect(page.getByRole('heading', { name: 'Workspace overview.' })).toBeVisible();
  await expect(page.getByRole('cell', { name: 'Signed in', exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Next page' }).click();
  await expect(page.getByRole('cell', { name: 'Signed out', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Next page' })).toBeDisabled();
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('button', { name: 'User Management', exact: true }).click();
  await page
    .getByRole('dialog', { name: /workspace/ })
    .getByRole('button', { name: 'View Users', exact: true })
    .click();
  await expect(page.getByRole('cell', { name: 'member@example.com', exact: true })).toBeVisible();
  await expect(page.getByRole('cell', { name: 'User', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Next page' })).toBeDisabled();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
  expect(
    await page.evaluate(
      () => Object.keys(localStorage).length + Object.keys(sessionStorage).length,
    ),
  ).toBe(0);
  await page.getByRole('button', { name: 'Admin profile menu' }).click();
  await page.getByRole('button', { name: 'Sign out', exact: true }).click();
  await expect(page).toHaveURL(/\/login$/);
  expect(errors).toEqual([]);
});

test('general user has a personal dashboard and cannot navigate to administration', async ({
  page,
}) => {
  await mockLogin(page, ['User']);
  let adminRequests = 0;
  await page.route('**/api/admin/**', async (route) => {
    adminRequests++;
    await route.fulfill({ status: 403, json: { title: 'Forbidden' } });
  });
  await signIn(page);
  await expect(page).toHaveURL(/\/home$/);
  await expect(page.getByText('GENERAL USER DASHBOARD', { exact: true })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Admin overview' })).toHaveCount(0);
  await page.evaluate(() => {
    history.pushState(null, '', '/admin');
    dispatchEvent(new PopStateEvent('popstate'));
  });
  await expect(page).toHaveURL(/\/home\?denied=1$/);
  await expect(page.getByRole('alert')).toContainText('Admin access is restricted.');
  expect(adminRequests).toBe(0);
  await page.getByRole('button', { name: 'Sign out', exact: true }).click();
  await page.getByRole('link', { name: 'Create an account' }).click();
  await expect(page.getByLabel('Mobile number', { exact: true })).toBeVisible();
  await expect(page.getByRole('combobox')).toHaveCount(0);
  await expect(page.getByLabel('Role', { exact: true })).toHaveCount(0);
});
