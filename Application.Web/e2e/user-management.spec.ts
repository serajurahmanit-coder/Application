import { expect, test, type Page } from '@playwright/test';

const oldPassword = 'Current-private-passphrase!';
const newPassword = 'New-private-passphrase!42';

async function login(page: Page, role: 'User' | 'Admin'): Promise<void> {
  await page.route('**/api/auth/login', (route) =>
    route.fulfill({
      json: {
        accessToken: 'management-jwt',
        accessTokenExpiresAt: new Date(Date.now() + 300000).toISOString(),
        refreshToken: 'management-refresh',
        refreshTokenExpiresAt: new Date(Date.now() + 86400000).toISOString(),
        tokenType: 'Bearer',
      },
    }),
  );
  await page.route('**/api/auth/me', (route) =>
    route.fulfill({
      json: {
        id: 'signed-in-id',
        userId: 'alex',
        firstName: 'Alex',
        middleName: null,
        lastName: 'Smith',
        email: 'alex@example.com',
        mobileNumber: '+919876543210',
        roles: [role],
        revision: 2,
      },
    }),
  );
  await page.route('**/core/WeatherForecast', (route) => route.fulfill({ json: [] }));
  await page.goto('/login');
  await expect(page.getByRole('button', { name: 'Sign in to Workspace' })).toHaveCSS(
    'font-size',
    '12px',
  );
  await page.getByLabel('Email or user ID', { exact: true }).fill('alex');
  await page.getByLabel('Password', { exact: true }).fill(oldPassword);
  await page.getByRole('button', { name: 'Sign in to Workspace' }).click();
  await expect(page).toHaveURL(role === 'Admin' ? /\/admin$/ : /\/home$/);
}

async function adminRoutes(page: Page): Promise<void> {
  await page.route('**/api/admin/**', (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path.endsWith('/summary'))
      return route.fulfill({
        json: {
          totalAccounts: 1,
          adminAccounts: 1,
          generalAccounts: 0,
          pendingVerification: 0,
          activityLast24Hours: 0,
        },
      });
    return route.fulfill({ json: { items: [], page: 1, pageSize: 20, totalCount: 0 } });
  });
}

test('user directory searches all pages and sorts data columns with accessible controls', async ({
  page,
}) => {
  await adminRoutes(page);
  const requests: URL[] = [];
  await page.route('**/api/admin/users?*', (route) => {
    const url = new URL(route.request().url());
    requests.push(url);
    const number = Number(url.searchParams.get('page') ?? 1);
    const names =
      number === 2
        ? ['Zara']
        : Array.from({ length: 20 }, (_, index) => (index === 0 ? 'Alex' : `Alex${index}`));
    return route.fulfill({
      json: {
        items: names.map((firstName) => ({
          id: firstName,
          userId: firstName + '-id',
          firstName,
          middleName: null,
          lastName: 'Smith',
          email: firstName.toLowerCase() + '@example.com',
          mobileNumber: '+919876543210',
          roles: ['User'],
          isActive: true,
          isManagedAccount: true,
          emailVerified: false,
          mobileVerified: false,
          isDevelopmentMobileAccount: false,
          verificationPending: false,
          lockoutEnd: null,
          revision: 0,
        })),
        page: number,
        pageSize: 20,
        totalCount: 21,
      },
    });
  });
  await login(page, 'Admin');
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('button', { name: 'User Management', exact: true }).click();
  await page
    .getByRole('dialog', { name: /workspace/ })
    .getByRole('button', { name: 'View Users', exact: true })
    .click();
  const grid = page.getByRole('region', { name: 'Account records' });
  await expect(grid.getByRole('cell', { name: 'Alex Smith', exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Next page' }).click();
  await expect(grid.getByRole('cell', { name: 'Zara Smith', exact: true })).toBeVisible();
  const loadedRequests = requests.length;
  await expect(page.getByRole('button', { name: 'Search', exact: true })).toHaveCount(0);
  for (const term of ['z', 'za', 'zar', 'zara@example.com']) {
    await page.getByLabel('Search users').fill(term);
    await expect(page.getByRole('status').filter({ hasText: '1 users matching' })).toBeVisible();
    await expect(grid.getByRole('cell', { name: 'Zara Smith', exact: true })).toBeVisible();
    expect(requests.length).toBe(loadedRequests);
  }
  await expect(page.getByRole('button', { name: 'Next page' })).toBeDisabled();
  for (const [label, key] of [
    ['Name', 'name'],
    ['Contact', 'contact'],
    ['Role', 'role'],
    ['Status', 'status'],
    ['Verification', 'verification'],
  ]) {
    const direction = key === 'name' ? 'descending' : 'ascending';
    const button = grid.getByRole('button', { name: `Sort by ${label} ${direction}` });
    await button.click();
    await expect(
      grid.getByRole('columnheader', { name: new RegExp(`Sort by ${label} `) }),
    ).toHaveAttribute('aria-sort', direction);
    expect(requests.length).toBe(loadedRequests);
  }
  await grid.getByRole('button', { name: 'Sort by Verification descending' }).click();
  expect(requests.length).toBe(loadedRequests);
  await page.getByLabel('Search users').fill('missing');
  await expect(
    grid.getByText('No users match your search. Clear search to see all users.'),
  ).toBeVisible();
  await page.getByRole('button', { name: 'Clear search' }).click();
  await expect(grid.getByRole('cell', { name: 'Alex Smith', exact: true })).toBeVisible();
  expect(requests.length).toBe(loadedRequests);
  await expect(page.getByLabel('Search users')).toHaveValue('');
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});

for (const viewport of [
  { width: 320, height: 568 },
  { width: 568, height: 320 },
  { width: 768, height: 700 },
  { width: 1440, height: 900 },
]) {
  test(`admin layout stays contained at ${viewport.width}px during loading and in popups`, async ({
    page,
  }, testInfo) => {
    await page.setViewportSize(viewport);
    await adminRoutes(page);
    let releaseSummary!: () => void;
    const summaryReady = new Promise<void>((resolve) => {
      releaseSummary = resolve;
    });
    await page.route('**/api/admin/summary', async (route) => {
      await summaryReady;
      await route.fulfill({
        json: {
          totalAccounts: 1,
          adminAccounts: 1,
          generalAccounts: 0,
          pendingVerification: 0,
          activityLast24Hours: 0,
        },
      });
    });
    const userId = 'long-account-name-'.repeat(5);
    await page.route('**/api/admin/users?*', (route) =>
      route.fulfill({
        json: {
          items: [
            {
              id: 'managed-id',
              userId,
              email: `${'long-contact-'.repeat(5)}@example.com`,
              mobileNumber: '+919876543210',
              roles: ['User'],
              isActive: true,
              isManagedAccount: true,
              emailVerified: false,
              mobileVerified: false,
              isDevelopmentMobileAccount: false,
              verificationPending: false,
              lockoutEnd: null,
              revision: 0,
            },
          ],
          page: 1,
          pageSize: 20,
          totalCount: 1,
        },
      }),
    );
    await login(page, 'Admin');
    await page.getByRole('button', { name: 'Administration menu' }).click();
    await page.getByRole('button', { name: 'User Management', exact: true }).click();
    await page
      .getByRole('dialog', { name: /workspace/ })
      .getByRole('button', { name: 'View Users', exact: true })
      .click();
    const add = page.getByRole('button', { name: 'Add user', exact: true });
    const loading = page.getByRole('button', { name: 'Refreshing...' });
    await expect(loading).toBeVisible();
    const loadingBox = (await add.boundingBox())!;
    releaseSummary();
    await expect(page.getByRole('button', { name: 'Refresh dashboard' })).toBeEnabled();
    const loadedBox = (await add.boundingBox())!;
    expect(Math.abs(loadingBox.x - loadedBox.x)).toBeLessThan(1);
    expect(Math.abs(loadingBox.y - loadedBox.y)).toBeLessThan(1);
    const refreshBox = (await page
      .getByRole('button', { name: 'Refresh dashboard' })
      .boundingBox())!;
    expect(loadedBox.x).toBeGreaterThan(refreshBox.x);
    expect(Math.abs(loadedBox.y - refreshBox.y)).toBeLessThan(1);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(
      true,
    );
    for (const button of [
      add,
      page.getByRole('button', { name: 'Refresh dashboard' }),
      page.getByRole('button', { name: 'Previous page' }),
      page.getByRole('button', { name: 'Next page' }),
      page.getByRole('button', { name: `More actions for ${userId}`, exact: true }),
      page.getByRole('button', { name: `Delete ${userId} (deactivate)`, exact: true }),
    ]) {
      const box = (await button.boundingBox())!;
      expect(box.x).toBeGreaterThanOrEqual(0);
      expect(box.x + box.width).toBeLessThanOrEqual(viewport.width);
    }
    await page.screenshot({ path: testInfo.outputPath('admin-layout.png'), fullPage: true });
    await add.click();
    const dialog = page.getByRole('dialog', { name: 'Add user' });
    await expect(dialog).toBeVisible();
    const bounds = (await dialog.boundingBox())!;
    expect(bounds.x).toBeGreaterThanOrEqual(0);
    expect(bounds.y).toBeGreaterThanOrEqual(0);
    expect(bounds.x + bounds.width).toBeLessThanOrEqual(viewport.width);
    expect(bounds.y + bounds.height).toBeLessThanOrEqual(viewport.height);
    for (const button of [
      dialog.getByRole('button', { name: 'Save user' }),
      dialog.getByRole('button', { name: 'Cancel' }),
      dialog.getByRole('button', { name: 'Close add user' }),
    ]) {
      await expect(button).toBeInViewport({ ratio: 1 });
    }
    const font = await dialog
      .getByLabel('First name', { exact: true })
      .evaluate((element) => getComputedStyle(element).fontFamily);
    expect(
      await dialog
        .getByLabel('Role', { exact: true })
        .evaluate((element) => getComputedStyle(element).fontFamily),
    ).toBe(font);
    expect(
      await dialog
        .getByRole('button', { name: 'Save user' })
        .evaluate((element) => getComputedStyle(element).fontFamily),
    ).toBe(font);
    expect(await dialog.evaluate((element) => element.scrollWidth <= element.clientWidth)).toBe(
      true,
    );
    const content = dialog.locator('.management-form-content');
    await content.evaluate((element) => {
      element.scrollTop = element.scrollHeight;
    });
    await expect(dialog.getByRole('button', { name: 'Save user' })).toBeInViewport({ ratio: 1 });
    await expect(dialog.getByRole('button', { name: 'Close add user' })).toBeInViewport({
      ratio: 1,
    });
    await page.screenshot({ path: testInfo.outputPath('admin-popup.png') });
    await dialog.getByRole('button', { name: 'Cancel' }).click();
    await page.getByRole('button', { name: 'Administration menu' }).click();
    const drawer = page.getByRole('dialog', { name: /workspace/ });
    expect(await drawer.evaluate((element) => element.scrollWidth <= element.clientWidth)).toBe(
      true,
    );
    await expect(drawer.getByRole('button', { name: 'Close administration menu' })).toBeInViewport({
      ratio: 1,
    });
  });
}

test('add user popup cancels without a write and keeps errors visible', async ({ page }) => {
  await adminRoutes(page);
  let creates = 0;
  await page.route('**/api/admin/users', (route) => {
    if (route.request().method() !== 'POST') return route.fallback();
    creates++;
    return route.fulfill({ status: 409, json: { title: 'User already exists.' } });
  });
  await login(page, 'Admin');
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('button', { name: 'User Management', exact: true }).click();
  await page
    .getByRole('dialog', { name: /workspace/ })
    .getByRole('button', { name: 'View Users', exact: true })
    .click();
  const add = page.getByRole('button', { name: 'Add user', exact: true });
  const refresh = page.getByRole('button', { name: 'Refresh dashboard' });
  expect((await add.boundingBox())!.x).toBeGreaterThan((await refresh.boundingBox())!.x);
  await add.click();
  const dialog = page.getByRole('dialog', { name: 'Add user' });
  await expect(dialog).toBeVisible();
  await dialog.getByLabel('First name', { exact: true }).fill('Discarded');
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(dialog).not.toBeVisible();
  await expect(add).toBeFocused();
  await add.click();
  await expect(dialog.getByLabel('First name', { exact: true })).toHaveValue('');
  await dialog.getByRole('button', { name: 'Close add user' }).click();
  await expect(dialog).not.toBeVisible();
  await add.click();
  await expect(dialog.getByRole('button', { name: 'Close add user' })).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(dialog).not.toBeVisible();
  expect(creates).toBe(0);
  await add.click();
  await dialog.getByLabel('First name', { exact: true }).fill('Member');
  await dialog.getByLabel('Last name', { exact: true }).fill('Example');
  await dialog.getByLabel('Email', { exact: true }).fill('member@example.com');
  await dialog.getByLabel('Mobile number', { exact: true }).fill('+919876543210');
  await dialog.getByLabel('Temporary password', { exact: true }).fill(newPassword);
  await dialog.getByLabel('Confirm temporary password', { exact: true }).fill(newPassword);
  await dialog.getByRole('button', { name: 'Save user' }).click();
  await expect(page.getByRole('alert').filter({ hasText: 'User already exists.' })).toBeVisible();
  await expect(dialog).toBeVisible();
  expect(creates).toBe(1);
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  expect(creates).toBe(1);
});

test('selected user activity opens from row menu and retains filter for paging and refresh', async ({
  page,
}) => {
  await adminRoutes(page);
  const accountId = 'c0d8c071-3c28-4bd0-9e90-8c8a9e3fb922';
  await page.route('**/api/admin/users?*', (route) =>
    route.fulfill({
      json: {
        items: [
          {
            id: accountId,
            userId: 'alex-id',
            firstName: 'Alex',
            lastName: 'Smith',
            middleName: null,
            email: 'alex@example.com',
            mobileNumber: '+919876543210',
            roles: ['User'],
            isActive: true,
            emailVerified: true,
            mobileVerified: false,
            isDevelopmentMobileAccount: false,
            verificationPending: false,
            lockoutEnd: null,
            isManagedAccount: false,
            revision: 0,
          },
        ],
        page: 1,
        pageSize: 20,
        totalCount: 1,
      },
    }),
  );
  const queries: URL[] = [];
  let fail = false;
  await page.route('**/api/admin/activity?*', (route) => {
    const url = new URL(route.request().url());
    queries.push(url);
    if (fail) return route.fulfill({ status: 503, json: { title: 'Activity unavailable' } });
    const selected = url.searchParams.get('userId');
    const number = Number(url.searchParams.get('page'));
    return route.fulfill({
      json: {
        items: selected
          ? [
              {
                id: number,
                actorId: accountId,
                actor: 'Alex Smith',
                action: number === 1 ? 'LoginSucceeded' : 'Logout',
                method: null,
                endpoint: null,
                statusCode: number === 1 ? 200 : 204,
                occurredAt: '2026-12-07T10:00:00Z',
                deviceType: number === 1 ? 'Mobile' : null,
                browser: number === 1 ? 'Edge' : null,
                operatingSystem: number === 1 ? 'Android' : null,
                ipAddress: number === 1 ? '192.168.1.25' : null,
                applicationHost: number === 1 ? 'localhost' : null,
                location: number === 1 ? 'Local/Private network' : null,
                sessionId: number === 1 ? 'session-reference' : null,
                outcome: number === 1 ? 'Success' : null,
                reason: number === 1 ? 'LoginSucceeded' : null,
                correlationId: number === 1 ? 'request-reference' : null,
              },
            ]
          : [],
        page: number,
        pageSize: 20,
        totalCount: selected ? 21 : 0,
      },
    });
  });
  await login(page, 'Admin');
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('button', { name: 'User Management', exact: true }).click();
  await page
    .getByRole('dialog', { name: /workspace/ })
    .getByRole('button', { name: 'View Users', exact: true })
    .click();
  await page.getByRole('button', { name: 'More actions for Alex Smith' }).click();
  await page.getByRole('button', { name: 'User activity for Alex Smith' }).click();
  await expect(page.getByRole('heading', { name: 'User activity: Alex Smith' })).toBeFocused();
  await expect(page.getByRole('cell', { name: 'Signed in', exact: true })).toBeVisible();
  const activityGrid = page.getByRole('region', { name: 'Activity records' });
  await expect(activityGrid.getByText('Mobile', { exact: true })).toBeVisible();
  await expect(activityGrid.getByText('Edge / Android', { exact: true })).toBeVisible();
  await expect(activityGrid.getByText('192.168.1.25', { exact: true })).toBeVisible();
  await expect(activityGrid.getByText('Local/Private network', { exact: true })).toBeVisible();
  const connectionDetails = activityGrid.getByLabel('Connection details for event 1');
  await connectionDetails.focus();
  await page.keyboard.press('Enter');
  await expect(activityGrid.getByText('localhost', { exact: true })).toBeVisible();
  await expect(activityGrid.getByText('session-reference', { exact: true })).toBeVisible();
  await expect(activityGrid.getByText('request-reference', { exact: true })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Account records' })).toHaveCount(0);
  expect(queries.at(-1)!.searchParams.get('userId')).toBe(accountId);
  expect(queries.at(-1)!.searchParams.get('page')).toBe('1');
  await page.getByRole('button', { name: 'Next page' }).click();
  await expect(page.getByRole('cell', { name: 'Signed out', exact: true })).toBeVisible();
  await expect(
    activityGrid.getByText('Unknown browser / Unknown OS', { exact: true }),
  ).toBeVisible();
  await expect(activityGrid.getByText('Unavailable', { exact: true })).toBeVisible();
  expect(queries.at(-1)!.searchParams.get('userId')).toBe(accountId);
  expect(queries.at(-1)!.searchParams.get('page')).toBe('2');
  await page.getByRole('button', { name: 'Refresh dashboard' }).click();
  await expect(page.getByRole('button', { name: 'Refresh dashboard' })).toBeEnabled();
  expect(queries.at(-1)!.searchParams.get('userId')).toBe(accountId);
  expect(queries.at(-1)!.searchParams.get('page')).toBe('2');
  await page.getByRole('button', { name: 'All activity', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Activity tracking', exact: true })).toBeVisible();
  expect(queries.at(-1)!.searchParams.has('userId')).toBe(false);
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page
    .getByRole('dialog', { name: /workspace/ })
    .getByRole('button', { name: 'View Users', exact: true })
    .click();
  await page.getByRole('button', { name: 'More actions for Alex Smith' }).click();
  fail = true;
  await page.getByRole('button', { name: 'User activity for Alex Smith' }).click();
  await expect(page.getByRole('alert')).toContainText(
    'The server could not complete your request.',
  );
  await expect(page.getByRole('cell', { name: 'Signed in', exact: true })).toHaveCount(0);
  await page.getByRole('button', { name: 'Back to users' }).click();
  await expect(page.getByRole('heading', { name: 'User directory', exact: true })).toBeVisible();
});

test('hamburger opens a left-side modal drawer with accessible dismissal', async ({ page }) => {
  await adminRoutes(page);
  await login(page, 'Admin');
  const hamburger = page.getByRole('button', { name: 'Administration menu' });
  await hamburger.click();
  const drawer = page.getByRole('dialog', { name: /workspace/ });
  const close = page.getByRole('button', { name: 'Close administration menu' });
  await expect(drawer).toBeVisible();
  await expect(close).toBeFocused();
  await expect.poll(async () => (await drawer.boundingBox())!.x).toBe(0);
  const box = await drawer.boundingBox();
  expect(box!.width).toBeLessThanOrEqual(300);
  expect(box!.height).toBe(page.viewportSize()!.height);
  expect(
    await drawer.evaluate((element) => getComputedStyle(element, '::backdrop').backgroundColor),
  ).toBe('rgba(0, 0, 0, 0.4)');
  await page.keyboard.press('Shift+Tab');
  expect(await drawer.evaluate((element) => element.contains(document.activeElement))).toBe(true);
  await page.keyboard.press('Escape');
  await expect(drawer).not.toBeVisible();
  await expect(hamburger).toBeFocused();
  await hamburger.click();
  await close.click();
  await expect(drawer).not.toBeVisible();
  await expect(hamburger).toBeFocused();
  await hamburger.click();
  await page.mouse.click(page.viewportSize()!.width - 10, page.viewportSize()!.height - 10);
  await expect(drawer).not.toBeVisible();
  await expect(hamburger).toBeFocused();
  await hamburger.click();
  await drawer.getByRole('button', { name: 'User Management', exact: true }).click();
  await expect(drawer.getByRole('button', { name: 'Add user', exact: true })).toBeVisible();
  for (const label of [
    'Admin overview',
    'User directory',
    'Update / inactivate user',
    'Reset any user password',
  ]) {
    await expect(drawer.getByText(label, { exact: true })).toHaveCount(0);
  }
  await drawer.getByRole('button', { name: 'Activity tracking' }).click();
  await expect(drawer).not.toBeVisible();
  await expect(page.getByRole('heading', { name: 'Activity tracking' })).toBeFocused();
  await expect(page.getByRole('region', { name: 'Activity records' })).toBeVisible();
  await expect(
    page.locator('#admin-records').getByRole('button', { name: 'Add user', exact: true }),
  ).toHaveCount(0);
  await expect(page.getByRole('region', { name: 'Account records' })).toHaveCount(0);
  await expect(page.getByRole('group', { name: 'Choose records' })).toHaveCount(0);
  await hamburger.click();
  await drawer.getByRole('button', { name: 'View Users', exact: true }).click();
  await expect(drawer).not.toBeVisible();
  await expect(page.getByRole('heading', { name: 'User directory' })).toBeFocused();
  await expect(page.getByRole('region', { name: 'Account records' })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Activity records' })).toHaveCount(0);
  await expect(page.getByLabel('Search users')).toBeVisible();
  await expect(
    page.locator('#admin-records').getByRole('button', { name: 'Add user', exact: true }),
  ).toBeVisible();
  await expect(page).toHaveURL(/\/admin$/);
});

test('hamburger User Management supports add/update/inactivate and manual password reset', async ({
  page,
}) => {
  const errors: string[] = [];
  page.on('pageerror', (error) => errors.push(error.message));
  let user = {
    id: 'managed-id',
    userId: 'member',
    firstName: 'Member',
    middleName: null,
    lastName: 'Example',
    email: 'member@example.com',
    mobileNumber: '+919876543210',
    roles: ['User'],
    isActive: true,
    isManagedAccount: true,
    emailVerified: false,
    mobileVerified: false,
    isDevelopmentMobileAccount: false,
    verificationPending: false,
    lockoutEnd: null,
    revision: 0,
  };
  let created = false;
  let resets = 0;
  let writes = 0;
  let updateAttempts = 0;
  await page.route('**/api/admin/**', async (route) => {
    expect(route.request().headers()['authorization']).toBe('Bearer management-jwt');
    const request = route.request();
    const path = new URL(request.url()).pathname;
    if (request.method() !== 'GET') writes++;
    if (request.method() === 'POST' && path.endsWith('/users')) {
      const body = request.postDataJSON();
      expect(body.temporaryPassword).toBe(newPassword);
      expect(body.user).not.toHaveProperty('userId');
      expect(body.user).toMatchObject({
        firstName: 'Member',
        middleName: null,
        lastName: 'Example',
        email: 'member@example.com',
        role: 'Admin',
        isActive: true,
      });
      user = { ...user, roles: ['Admin'] };
      created = true;
      await route.fulfill({ json: { userId: user.id, message: 'User saved.' } });
    } else if (request.method() === 'PUT') {
      const body = request.postDataJSON();
      expect(body.revision).toBe(1);
      expect(body.isActive).toBe(false);
      expect(body.role).toBe('User');
      updateAttempts++;
      if (updateAttempts === 1) {
        return route.fulfill({ status: 409, json: { title: 'Unable to update user.' } });
      }
      user = { ...user, roles: ['User'], isActive: false, revision: 1 };
      await route.fulfill({ json: { message: 'Account updated; sessions revoked.' } });
    } else if (request.method() === 'POST' && path.endsWith('/deactivate')) {
      expect(request.postDataJSON()).toEqual({ revision: 0 });
      user = { ...user, isActive: false, revision: 1 };
      await route.fulfill({ json: { message: 'User deactivated, not permanently deleted.' } });
    } else if (request.method() === 'POST' && path.endsWith('/password')) {
      expect(request.postDataJSON()).toEqual({ temporaryPassword: newPassword, revision: 1 });
      resets++;
      await route.fulfill({ json: { message: 'Temporary password set. Share it securely.' } });
    } else if (path.endsWith('/summary')) {
      await route.fulfill({
        json: {
          totalAccounts: 1,
          adminAccounts: 1,
          generalAccounts: 0,
          pendingVerification: 0,
          activityLast24Hours: 1,
        },
      });
    } else {
      await route.fulfill({
        json: {
          items: path.endsWith('/users') && created ? [user] : [],
          page: 1,
          pageSize: 20,
          totalCount: created ? 1 : 0,
        },
      });
    }
  });
  await login(page, 'Admin');
  const hamburger = page.getByRole('button', { name: 'Administration menu', exact: true });
  await hamburger.focus();
  await page.keyboard.press('Enter');
  await expect(hamburger).toHaveAttribute('aria-expanded', 'true');
  const tools = page.getByRole('navigation', { name: 'Administration tools' });
  await tools.getByRole('button', { name: 'User Management' }).focus();
  await page.keyboard.press('Enter');
  await tools.getByRole('button', { name: 'Add user', exact: true }).click();
  await page.getByLabel('First name', { exact: true }).fill('Member');
  await page.getByLabel('Last name', { exact: true }).fill('Example');
  await page.getByLabel('Email', { exact: true }).fill('member@example.com');
  await page.getByLabel('Mobile number', { exact: true }).fill('+919876543210');
  await page.getByLabel('Role', { exact: true }).selectOption('Admin');
  await page.getByLabel('Temporary password', { exact: true }).fill(newPassword);
  await page.getByLabel('Confirm temporary password', { exact: true }).fill(newPassword);
  await page.getByRole('button', { name: 'Save user', exact: true }).click();
  await expect(page.getByRole('status').filter({ hasText: 'User saved.' })).toBeVisible();
  const actions = [
    ['More actions for Member Example', 'More actions'],
    ['Update Member Example', 'Update user'],
    ['Delete Member Example (deactivate)', 'Deactivate this user'],
  ];
  for (const [label, title] of actions) {
    const action = page.getByRole('button', { name: label, exact: true });
    await expect(action).toHaveAttribute('title', title);
    await expect(action).toHaveCSS('font-size', '12px');
    await expect(action.locator('svg[aria-hidden="true"]')).toBeVisible();
    await expect(action).toHaveText('');
  }
  const moreActions = page.getByRole('button', {
    name: 'More actions for Member Example',
    exact: true,
  });
  const viewAction = page.getByRole('button', { name: 'View Member Example', exact: true });
  const changePassword = page.getByRole('button', {
    name: 'Change password for Member Example',
    exact: true,
  });
  const row = moreActions.locator('xpath=ancestor::tr');
  const brandGreen = await page.evaluate(() =>
    getComputedStyle(document.documentElement).getPropertyValue('--green').trim(),
  );
  const expectedGreen = await page.evaluate((color) => {
    const probe = document.createElement('span');
    probe.style.color = color;
    document.body.append(probe);
    const resolved = getComputedStyle(probe).color;
    probe.remove();
    return resolved;
  }, brandGreen);
  await expect(row.locator('.directory-avatar')).toHaveCSS('background-color', expectedGreen);
  for (const selector of [
    '.directory-user strong',
    '.admin-contact',
    '.directory-role',
    '.directory-status',
  ]) {
    for (const text of await row.locator(selector).all())
      await expect(text).toHaveCSS('font-size', '13px');
  }
  await expect(row.locator('.directory-avatar')).toHaveCSS('font-size', '13px');
  await expect(viewAction).not.toBeVisible();
  await moreActions.click();
  await expect(viewAction).toBeVisible();
  await expect(viewAction).toHaveCSS('font-size', '12px');
  await expect(changePassword).toHaveCSS('font-size', '12px');
  await expect(changePassword).toBeVisible();
  await expect(moreActions).toHaveAttribute('aria-expanded', 'true');
  const menu = page.locator('.user-actions-popover:popover-open');
  await expect(menu).toBeInViewport({ ratio: 1 });
  await page.keyboard.press('Escape');
  await expect(viewAction).not.toBeVisible();
  await expect(moreActions).toBeFocused();
  await moreActions.click();
  await page.getByRole('heading', { name: 'User directory' }).click();
  await expect(viewAction).not.toBeVisible();
  await moreActions.focus();
  await page.keyboard.press('Enter');
  await page.keyboard.press('Tab');
  await expect(viewAction).toBeFocused();
  await page.keyboard.press('Enter');
  const view = page.getByRole('dialog', { name: 'View user' });
  await expect(view).toBeVisible();
  await expect(view.getByRole('button', { name: 'Close user dialog' })).toBeFocused();
  await expect(view.locator('p').filter({ hasText: 'member@example.com' })).toBeVisible();
  await view.getByRole('button', { name: 'Update user' }).click();
  const update = page.getByRole('dialog', { name: 'Update user' });
  await expect(update).toBeVisible();
  await expect(update.getByLabel('First name', { exact: true })).toHaveValue('Member');
  await update.getByLabel('First name', { exact: true }).fill('Discarded');
  await update.getByRole('button', { name: 'Cancel' }).click();
  await expect(update).not.toBeVisible();
  await expect(moreActions).toBeFocused();
  await page.getByRole('button', { name: 'Update Member Example', exact: true }).click();
  await expect(update.getByLabel('First name', { exact: true })).toHaveValue('Member');
  await update.getByRole('button', { name: 'Close user dialog' }).click();
  await moreActions.click();
  await changePassword.click();
  const reset = page.getByRole('dialog', { name: 'Set temporary password' });
  await expect(reset).toBeVisible();
  await reset.getByLabel('Temporary password', { exact: true }).fill(newPassword);
  await page.keyboard.press('Escape');
  await expect(reset).not.toBeVisible();
  await page
    .getByRole('button', { name: 'Delete Member Example (deactivate)', exact: true })
    .click();
  const remove = page.getByRole('dialog', { name: 'Delete user (deactivate)' });
  await expect(remove.getByText(/not permanently deleted/)).toBeVisible();
  await remove.getByRole('button', { name: 'Cancel', exact: true }).click();
  await expect(remove).not.toBeVisible();
  expect(writes).toBe(1);
  await expect(page.getByRole('cell', { name: 'Active', exact: true })).toBeVisible();
  await page
    .getByRole('button', { name: 'Delete Member Example (deactivate)', exact: true })
    .click();
  await remove.getByRole('button', { name: 'Confirm deactivate' }).click();
  await expect(remove).not.toBeVisible();
  await expect(page.getByRole('cell', { name: 'Disabled', exact: true })).toBeVisible();
  const deactivate = page.getByRole('button', {
    name: 'Delete Member Example (deactivate)',
    exact: true,
  });
  await expect(deactivate).toBeDisabled();
  await expect(deactivate).toHaveAttribute('title', 'User is already inactive');
  await page.getByRole('button', { name: 'Update Member Example', exact: true }).click();
  await update.getByLabel('Role', { exact: true }).selectOption('User');
  await update.getByRole('button', { name: 'Save user', exact: true }).click();
  await expect(page.getByRole('alert').filter({ hasText: 'Unable to update user.' })).toBeVisible();
  await expect(update.getByLabel('Role', { exact: true })).toHaveValue('User');
  await update.getByRole('button', { name: 'Save user', exact: true }).click();
  await expect(update).not.toBeVisible();
  await expect(page.getByRole('cell', { name: 'Disabled', exact: true })).toBeVisible();
  await moreActions.click();
  await changePassword.click();
  await expect(reset.getByLabel('Temporary password', { exact: true })).toHaveValue('');
  await reset.getByLabel('Temporary password', { exact: true }).fill(newPassword);
  await reset.getByLabel('Confirm temporary password', { exact: true }).fill(newPassword);
  await reset.getByRole('button', { name: 'Set temporary password', exact: true }).click();
  await expect(reset).not.toBeVisible();
  await expect(
    page.getByRole('status').filter({ hasText: 'Temporary password set.' }),
  ).toBeVisible();
  expect(resets).toBe(1);
  await hamburger.click();
  await tools.getByRole('button', { name: 'User Management' }).focus();
  await page.keyboard.press('Escape');
  await expect(hamburger).toBeFocused();
  await expect(hamburger).toHaveAttribute('aria-expanded', 'false');
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
  expect(
    await page.evaluate(
      () => Object.keys(localStorage).length + Object.keys(sessionStorage).length,
    ),
  ).toBe(0);
  expect(errors).toEqual([]);
});

test('admin profile icon opens own editable profile and signs out after save', async ({ page }) => {
  await adminRoutes(page);
  await page.route('**/api/admin/users/signed-in-id', (route) => {
    expect(route.request().method()).toBe('PUT');
    expect(route.request().postDataJSON()).toEqual({
      firstName: 'Alex',
      middleName: null,
      lastName: 'Smith',
      email: 'new@example.com',
      mobileNumber: '+919876543210',
      role: 'Admin',
      isActive: true,
      revision: 2,
    });
    return route.fulfill({ json: { message: 'User saved.' } });
  });
  await login(page, 'Admin');
  const menu = page.getByRole('button', { name: 'Admin profile menu' });
  const hamburger = page.getByRole('button', { name: 'Administration menu' });
  const hbox = await hamburger.boundingBox();
  const pbox = await menu.boundingBox();
  expect(hbox!.x).toBeLessThan(60);
  expect(pbox!.x + pbox!.width).toBeGreaterThan(page.viewportSize()!.width - 65);
  await menu.focus();
  await page.keyboard.press('Enter');
  await expect(menu).toHaveAttribute('aria-expanded', 'true');
  await page.getByRole('link', { name: 'Manage profile' }).click();
  await expect(page.getByRole('heading', { name: 'Manage profile' })).toBeVisible();
  await page.getByLabel('Email', { exact: true }).fill('new@example.com');
  await page.getByRole('button', { name: 'Save profile' }).click();
  await expect(page).toHaveURL(/\/login\?changed=1$/);
  await expect(page.getByRole('status')).toContainText('account was updated');
});

for (const role of ['User', 'Admin'] as const) {
  test(`${role} changes own password from Profile and sees the email delivery outcome`, async ({
    page,
  }) => {
    await adminRoutes(page);
    const notificationSent = role === 'User';
    await page.route('**/api/auth/change-password', (route) => {
      expect(route.request().headers()['authorization']).toBe('Bearer management-jwt');
      expect(route.request().postDataJSON()).toEqual({
        currentPassword: oldPassword,
        newPassword,
        confirmPassword: newPassword,
      });
      return route.fulfill({
        json: {
          passwordChanged: true,
          notificationSent,
          message: notificationSent
            ? 'Password changed and email notification sent.'
            : 'Your password was changed, but the email notification could not be sent. Sign in with your new password.',
        },
      });
    });
    await login(page, role);
    if (role === 'Admin') {
      await page.getByRole('button', { name: 'Admin profile menu' }).click();
      await page.getByRole('link', { name: 'Change password', exact: true }).click();
      await expect(page).toHaveURL(/\/profile\?section=password$/);
    } else {
      await page.getByRole('link', { name: 'Profile', exact: true }).click();
      await expect(page).toHaveURL(/\/profile$/);
    }
    await page.getByLabel('Current password', { exact: true }).fill(oldPassword);
    await page.getByLabel('New password', { exact: true }).fill(newPassword);
    await page.getByLabel('Confirm new password', { exact: true }).fill(newPassword);
    await page.getByRole('button', { name: 'Change password', exact: true }).click();
    await expect(page.getByRole('alert')).toContainText(
      notificationSent ? 'email notification sent' : 'email notification could not be sent',
    );
    await expect(page.getByLabel('Current password', { exact: true })).toHaveCount(0);
    await page.getByRole('link', { name: 'Sign in with new password' }).click();
    await expect(page).toHaveURL(/\/login$/);
    expect(
      await page.evaluate(
        () => Object.keys(localStorage).length + Object.keys(sessionStorage).length,
      ),
    ).toBe(0);
    expect(
      await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
    ).toBe(true);
  });
}
