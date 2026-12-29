import { expect, test } from '@playwright/test';

test('development mobile OTP signup, reload, resend, verify and login', async ({ page }) => {
  const email = 'mobile@example.com';
  const password = 'A-long-private-passphrase!';
  const challenge = {
    email,
    mobileNumber: '+919876543210',
    verificationMethod: 'mobile-test',
    developmentCode: '048291',
    codeExpiresAt: new Date(Date.now() + 600000).toISOString(),
  };
  await page.route('**/api/auth/signup', (route) =>
    route.fulfill({ status: 202, json: challenge }),
  );
  await page.route('**/api/auth/resend-mobile', (route) =>
    route.fulfill({
      status: 202,
      json: { ...challenge, developmentCode: '039182' },
    }),
  );
  await page.route('**/api/auth/verify-mobile', async (route) => {
    const request = route.request().postDataJSON();
    expect(request.email).toBe(email);
    if (request.code !== '039182') {
      await route.fulfill({
        status: 400,
        json: { title: 'The mobile test code is invalid or has expired.' },
      });
    } else {
      await route.fulfill({ status: 204 });
    }
  });
  await page.route('**/api/auth/login', (route) =>
    route.fulfill({
      json: {
        accessToken: 'test-token',
        accessTokenExpiresAt: new Date(Date.now() + 300000).toISOString(),
        refreshToken: 'test-refresh',
        refreshTokenExpiresAt: new Date(Date.now() + 86400000).toISOString(),
        tokenType: 'Bearer',
      },
    }),
  );
  await page.route('**/api/auth/me', (route) =>
    route.fulfill({
      json: {
        id: 'test-user',
        userId: email,
        email,
        mobileNumber: '+919876543210',
        emailVerified: false,
        mobileVerified: true,
        isDevelopmentMobileAccount: true,
      },
    }),
  );
  await page.route('**/core/WeatherForecast', (route) => route.fulfill({ json: [] }));
  await page.goto('/signup');
  await page.getByLabel('First name', { exact: true }).fill('Alex');
  await page.getByLabel('Last name', { exact: true }).fill('Smith');
  await page.getByLabel('Email address', { exact: true }).fill(email);
  await page.getByLabel('Mobile number', { exact: true }).fill('+919876543210');
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByLabel('Confirm password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Create account', exact: true }).click();
  await expect(page).toHaveURL(/\/verify-mobile$/);
  await expect(page.getByRole('heading', { name: 'Test mobile OTP.' })).toBeVisible();
  await expect(page.getByRole('note')).toContainText('No SMS is sent.');
  await expect(page.getByTestId('development-otp')).toHaveText('048291');
  await expect(page.getByRole('button', { name: /New code in/ })).toBeDisabled();
  expect(await page.evaluate(() => JSON.stringify(history.state))).not.toContain('048291');
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
  await page.reload();
  await expect(page.getByTestId('development-otp')).toHaveCount(0);
  await page.getByRole('button', { name: 'Generate new test code' }).click();
  await expect(page.getByTestId('development-otp')).toHaveText('039182');
  await page.getByLabel('Mobile test code', { exact: true }).fill('048291');
  await page.getByRole('button', { name: 'Verify mobile test code' }).click();
  await expect(page.getByRole('alert')).toContainText('invalid or has expired');
  await page.getByLabel('Mobile test code', { exact: true }).fill('039182');
  await page.getByRole('button', { name: 'Verify mobile test code' }).click();
  await expect(page).toHaveURL(/\/login\?verified=mobile-test$/);
  await expect(page.getByRole('status')).toContainText(
    'Mobile test verification complete (no SMS sent).',
  );
  await page.getByLabel('Email or user ID', { exact: true }).fill(email);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in to Workspace' }).click();
  await expect(page).toHaveURL(/\/home$/);
  await expect(page.getByText('Mobile test verified (no SMS)', { exact: true })).toBeVisible();
  await expect(page.getByText('Email verified', { exact: true })).toHaveCount(0);
  expect(
    await page.evaluate(
      () => Object.keys(localStorage).length + Object.keys(sessionStorage).length,
    ),
  ).toBe(0);
});
