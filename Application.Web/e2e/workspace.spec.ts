import { expect, test } from '@playwright/test';

const password = 'A-long-private-passphrase!';

test('signup, email verification, login, protected home and logout work', async ({ page }) => {
  const errors: string[] = [];
  page.on('pageerror', (error) => errors.push(error.message));
  await page.route('**/api/auth/signup', async (route) => {
    expect(route.request().postDataJSON()).toEqual({
      firstName: 'Alex',
      middleName: null,
      lastName: 'Smith',
      email: 'alex@example.com',
      mobileNumber: '+91 98765 43210',
      password,
      confirmPassword: password,
    });
    await route.fulfill({
      status: 202,
      json: {
        email: 'alex@example.com',
        codeExpiresAt: new Date(Date.now() + 600000).toISOString(),
      },
    });
  });
  let verifyAttempts = 0;
  await page.route('**/api/auth/verify-email', async (route) => {
    verifyAttempts++;
    if (verifyAttempts === 1) {
      await route.fulfill({
        status: 400,
        json: { title: 'The verification code is invalid or has expired.' },
      });
      return;
    }
    expect(route.request().postDataJSON()).toEqual({ email: 'alex@example.com', code: '482913' });
    await route.fulfill({ status: 204 });
  });
  await page.route('**/api/auth/login', async (route) => {
    expect(route.request().postDataJSON()).toEqual({ userId: 'alex@example.com', password });
    await route.fulfill({
      json: {
        accessToken: 'test-signed-token',
        accessTokenExpiresAt: new Date(Date.now() + 300000).toISOString(),
        refreshToken: 'test-refresh-token',
        refreshTokenExpiresAt: new Date(Date.now() + 86400000).toISOString(),
        tokenType: 'Bearer',
      },
    });
  });
  await page.route('**/api/auth/me', async (route) => {
    expect(route.request().headers()['authorization']).toBe('Bearer test-signed-token');
    await route.fulfill({
      json: {
        id: 'test-user',
        userId: 'alex-generated-id',
        firstName: 'Alex',
        middleName: null,
        lastName: 'Smith',
        email: 'alex@example.com',
        mobileNumber: '+919876543210',
      },
    });
  });
  await page.route('**/core/WeatherForecast', async (route) => {
    expect(route.request().headers()['authorization']).toBe('Bearer test-signed-token');
    await route.fulfill({
      json: [{ date: '2026-12-02', temperatureC: 22, temperatureF: 71, summary: 'Mild' }],
    });
  });
  await page.route('**/api/auth/logout', async (route) => {
    expect(route.request().postDataJSON()).toEqual({ refreshToken: 'test-refresh-token' });
    await route.fulfill({ status: 204 });
  });
  await page.goto('/home');
  await expect(page).toHaveURL(/\/login$/);
  await expect(page.getByRole('heading', { name: 'Welcome back.' })).toBeVisible();
  await page.getByRole('link', { name: 'Create an account' }).click();
  await expect(page.getByRole('heading', { name: 'Create your account.' })).toBeVisible();
  await page.getByLabel('First name', { exact: true }).fill('Alex');
  await page.getByLabel('Last name', { exact: true }).fill('Smith');
  await page.getByLabel('Email address', { exact: true }).fill('alex@example.com');
  await page.getByLabel('Mobile number', { exact: true }).fill('+91 98765 43210');
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByLabel('Confirm password', { exact: true }).fill('mismatch');
  await page.getByRole('button', { name: 'Create account', exact: true }).click();
  await expect(page.getByText('Enter the same password again.')).toBeVisible();
  await page.getByLabel('Confirm password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Create account', exact: true }).click();
  await expect(page).toHaveURL(/\/verify-email$/);
  await expect(page.getByRole('heading', { name: 'Verify your email.' })).toBeVisible();
  await expect(page.getByText('alex@example.com', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: /Resend in \d+s/ })).toBeDisabled();
  const code = page.getByLabel('Verification code', { exact: true });
  await expect(code).toHaveAttribute('autocomplete', 'one-time-code');
  await code.fill('111111');
  await page.getByRole('button', { name: 'Verify email' }).click();
  await expect(page.getByRole('alert')).toHaveText(
    'The verification code is invalid or has expired.',
  );
  await code.pressSequentially('48a2913');
  await expect(code).toHaveValue('482913');
  await page.getByRole('button', { name: 'Verify email' }).click();
  await expect(page).toHaveURL(/\/login\?verified=1$/);
  await expect(page.getByRole('status')).toContainText('Email verified');
  await page.getByLabel('Email or user ID', { exact: true }).fill('alex@example.com');
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Show password' }).click();
  await expect(page.getByLabel('Password', { exact: true })).toHaveAttribute('type', 'text');
  await page.getByRole('button', { name: 'Hide password' }).click();
  await page.getByRole('button', { name: 'Sign in to Workspace' }).click();
  await expect(page).toHaveURL(/\/home$/);
  await expect(page.getByRole('heading', { name: 'Hello, Alex Smith.' })).toBeVisible();
  await expect(page.getByText('Login user ID: alex-generated-id')).toBeVisible();
  await expect(page.getByText('Mobile +919876543210')).toBeVisible();
  await expect(page.getByRole('cell', { name: 'Mild', exact: true })).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
  expect(
    await page.evaluate(
      () => Object.keys(localStorage).length + Object.keys(sessionStorage).length,
    ),
  ).toBe(0);
  await page.getByRole('button', { name: 'Sign out', exact: true }).click();
  await expect(page).toHaveURL(/\/login$/);
  expect(errors).toEqual([]);
});

test('login layout is responsive and invalid credentials are reported', async ({ page }) => {
  await page.route('**/api/auth/login', (route) =>
    route.fulfill({ status: 401, json: { title: 'Invalid email, user ID or password.' } }),
  );
  await page.goto('/login');
  await expect(page.getByRole('button', { name: 'Sign in to Workspace' })).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
  await page.getByLabel('Email or user ID', { exact: true }).fill('alex.smith');
  await page.getByLabel('Password', { exact: true }).fill('wrong-password');
  await page.getByRole('button', { name: 'Sign in to Workspace' }).click();
  await expect(page.getByRole('alert')).toHaveText('Invalid email, user ID or password.');
  await expect(page.getByRole('button', { name: 'Sign in to Workspace' })).toBeEnabled();
});
