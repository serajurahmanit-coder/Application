import { expect, test, type Page } from '@playwright/test';
const userId = '11111111-1111-1111-1111-111111111111';
async function login(page: Page, role: string, landing: string): Promise<void> {
  await page.route('**/api/auth/login', (route) =>
    route.fulfill({
      json: {
        accessToken: 'role-module-token',
        accessTokenExpiresAt: new Date(Date.now() + 300000).toISOString(),
        refreshToken: 'role-module-refresh',
        refreshTokenExpiresAt: new Date(Date.now() + 86400000).toISOString(),
        tokenType: 'Bearer',
      },
    }),
  );
  await page.route('**/api/auth/me', (route) =>
    route.fulfill({
      json: { id: userId, userId: 'alex', firstName: 'Alex', lastName: 'Smith', roles: [role] },
    }),
  );
  await page.route('**/core/WeatherForecast', (route) => route.fulfill({ json: [] }));
  await page.route('**/api/admin/summary', (route) => route.fulfill({ json: {} }));
  await page.route('**/api/admin/users?*', (route) =>
    route.fulfill({ json: { items: [], page: 1, pageSize: 20, totalCount: 0 } }),
  );
  await page.route('**/api/admin/activity?*', (route) =>
    route.fulfill({ json: { items: [], page: 1, pageSize: 20, totalCount: 0 } }),
  );
  await page.goto('/login');
  await page.getByLabel('Email or user ID', { exact: true }).fill('alex');
  await page.getByLabel('Password', { exact: true }).fill('Private-development-password!');
  await page.getByRole('button', { name: 'Sign in to Workspace' }).click();
  await expect(page).toHaveURL(new RegExp(landing + '$'));
}
test('Manager creates, edits and deletes customer links and cannot access billing administration', async ({
  page,
}) => {
  let customers: { id: string; name: string; contact: string; userId: string }[] = [];
  await page.route('**/api/customers**', (route) => {
    const request = route.request();
    if (request.method() === 'POST') {
      customers = [{ id: 'customer', ...request.postDataJSON() }];
      return route.fulfill({ json: customers[0] });
    }
    if (request.method() === 'PUT') {
      customers = [{ id: 'customer', ...request.postDataJSON() }];
      return route.fulfill({ json: customers[0] });
    }
    if (request.method() === 'DELETE') {
      customers = [];
      return route.fulfill({ status: 204 });
    }
    return route.fulfill({ json: customers });
  });
  await login(page, 'Manager', '/customers');
  await expect(page.getByRole('link', { name: 'Billing administration' })).toHaveCount(0);
  await page.getByRole('button', { name: 'Add customer', exact: true }).click();
  await page.getByLabel('Name', { exact: true }).fill('Acme');
  await page.getByLabel('Contact', { exact: true }).fill('acme@example.test');
  await page.getByLabel('Existing User account GUID').fill('bad-guid');
  await page.getByRole('button', { name: 'Save customer' }).click();
  await expect(page.getByRole('alert')).toContainText('valid User account GUID');
  await page.getByLabel('Existing User account GUID').fill(userId);
  await page.getByRole('button', { name: 'Save customer' }).click();
  await expect(page.getByRole('row').filter({ hasText: 'Acme' })).toContainText(userId);
  await page.getByRole('button', { name: 'Edit Acme', exact: true }).click();
  await page.getByLabel('Name', { exact: true }).fill('Acme Updated');
  await page.getByRole('button', { name: 'Save customer' }).click();
  await expect(page.getByRole('row').filter({ hasText: 'Acme Updated' })).toBeVisible();
  await page.getByRole('button', { name: 'Delete Acme Updated', exact: true }).click();
  await page.getByRole('button', { name: 'Delete customer', exact: true }).click();
  await expect(page.getByRole('row').filter({ hasText: 'Acme Updated' })).toHaveCount(0);
  await page.evaluate(() => {
    history.pushState({}, '', '/admin/subscriptions');
    window.dispatchEvent(new PopStateEvent('popstate'));
  });
  await expect(page).toHaveURL(/\/customers\?denied=1$/);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});
test('User creates and views linked-customer tickets without support mutation controls', async ({
  page,
}) => {
  let tickets: object[] = [];
  let body: unknown;
  await page.route('**/api/tickets**', (route) => {
    if (route.request().method() === 'POST') {
      body = route.request().postDataJSON();
      tickets = [
        {
          id: 'ticket',
          customerId: 'customer',
          ...route.request().postDataJSON(),
          status: 'Open',
          resolution: null,
          createdAt: new Date().toISOString(),
        },
      ];
      return route.fulfill({ json: tickets[0] });
    }
    return route.fulfill({ json: tickets });
  });
  await login(page, 'User', '/home');
  await page.getByRole('link', { name: 'Tickets', exact: true }).click();
  await page.getByRole('button', { name: 'Create ticket', exact: true }).click();
  await page.getByLabel('Subject', { exact: true }).fill('Cannot access report');
  await page.getByLabel('Description', { exact: true }).fill('Please review my account.');
  await page.getByRole('button', { name: 'Submit ticket' }).click();
  await expect(page.getByRole('row').filter({ hasText: 'Cannot access report' })).toBeVisible();
  expect(body).toEqual({
    subject: 'Cannot access report',
    description: 'Please review my account.',
  });
  await page.getByRole('button', { name: 'View ticket', exact: true }).click();
  await expect(page.getByRole('dialog')).toContainText('Pending support response');
  await expect(page.getByLabel('Status', { exact: true })).toHaveCount(1);
  await expect(page.getByRole('button', { name: 'Save ticket' })).toHaveCount(0);
});
test('Support progresses and resolves tickets with a required resolution', async ({ page }) => {
  let ticket = {
    id: 'ticket',
    customerId: 'customer',
    subject: 'Account issue',
    description: 'Help me sign in',
    status: 'Open',
    resolution: null as string | null,
    createdAt: new Date().toISOString(),
  };
  await page.route('**/api/tickets**', (route) => {
    if (route.request().method() === 'PUT') {
      ticket = { ...ticket, ...route.request().postDataJSON() };
      return route.fulfill({ json: ticket });
    }
    return route.fulfill({ json: [ticket] });
  });
  await login(page, 'Support', '/tickets');
  await expect(page.getByRole('button', { name: 'Create ticket' })).toHaveCount(0);
  await page.getByRole('button', { name: 'Handle ticket' }).click();
  await page.getByLabel('Status', { exact: true }).last().selectOption('InProgress');
  await page.getByRole('button', { name: 'Save ticket' }).click();
  await expect(page.getByRole('row').filter({ hasText: 'Account issue' })).toContainText(
    'In Progress',
  );
  await page.getByRole('button', { name: 'Handle ticket' }).click();
  await page.getByLabel('Status', { exact: true }).last().selectOption('Resolved');
  await page.getByRole('button', { name: 'Save ticket' }).click();
  await expect(page.getByRole('alert')).toContainText('Enter a resolution');
  await page.getByLabel('Resolution / support notes').fill('Account restored');
  await page.getByRole('button', { name: 'Save ticket' }).click();
  await expect(page.getByRole('row').filter({ hasText: 'Account issue' })).toContainText(
    'Account restored',
  );
});
test('Accountant sees actual payments and subscription report without billing controls', async ({
  page,
}) => {
  await page.route('**/api/payments', (route) =>
    route.fulfill({
      json: [
        {
          id: 'payment',
          userId,
          orderId: 'order_test',
          paymentId: 'pay_test',
          amount: 900,
          currency: 'INR',
          status: 'Captured',
          createdAt: new Date().toISOString(),
        },
      ],
    }),
  );
  await page.route('**/api/reports/subscriptions?*', (route) =>
    route.fulfill({
      json: [
        {
          userId,
          displayName: 'Acme User',
          planName: 'Professional',
          status: 'Active',
          trialEndsAt: null,
          currentPeriodEnd: null,
        },
      ],
    }),
  );
  await login(page, 'Accountant', '/payments');
  await expect(page.getByRole('region', { name: 'Payment records' })).toContainText('pay_test');
  await expect(page.getByRole('region', { name: 'Subscription report' })).toContainText(
    'Professional',
  );
  await expect(page.getByRole('link', { name: 'Billing administration' })).toHaveCount(0);
  await page.getByLabel('Search payments').fill('not-found');
  await expect(page.getByRole('region', { name: 'Payment records' })).toContainText(
    'No matching payments',
  );
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});
test('Super Admin sees fixed permission matrix and Admin remains users-only', async ({ page }) => {
  await login(page, 'Super Admin', '/admin');
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('link', { name: 'Role permissions', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Role permissions', exact: true })).toBeVisible();
  await expect(page.locator('tbody tr')).toHaveCount(6);
  await expect(page.locator('tbody tr').filter({ hasText: 'Manage Users' })).toContainText('—');
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('button', { name: 'Subscription management' }).click();
  await expect(page.getByRole('link', { name: 'View plans' })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(page.getByRole('button', { name: 'Administration menu' })).toHaveAttribute(
    'aria-expanded',
    'false',
  );
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});
for (const [role, landing, allowed] of [
  ['Manager', '/customers', 'Customers'],
  ['Support', '/tickets', 'Tickets'],
  ['Accountant', '/payments', 'Payments & reports'],
  ['User', '/home', 'Tickets'],
] as const) {
  test(`${role} sees only their permitted module in the standard drawer`, async ({ page }) => {
    await page.route('**/api/customers**', (route) => route.fulfill({ json: [] }));
    await page.route('**/api/tickets**', (route) => route.fulfill({ json: [] }));
    await page.route('**/api/payments**', (route) => route.fulfill({ json: [] }));
    await page.route('**/api/reports/subscriptions**', (route) => route.fulfill({ json: [] }));
    await login(page, role, landing);
    if (role === 'User') await page.getByRole('link', { name: 'Tickets', exact: true }).click();
    await page.getByRole('button', { name: 'Administration menu' }).click();
    const drawer = page.getByRole('dialog');
    for (const label of ['Role permissions', 'Customers', 'Tickets', 'Payments & reports']) {
      await expect(drawer.getByRole('link', { name: label, exact: true })).toHaveCount(
        label === allowed ? 1 : 0,
      );
    }
    await expect(drawer.getByRole('button', { name: 'User Management' })).toHaveCount(0);
    await page.keyboard.press('Escape');
    await page.getByRole('button', { name: 'Profile menu' }).click();
    await expect(page.getByRole('link', { name: 'My subscription' })).toBeVisible();
    await expect(page.getByRole('link', { name: 'Manage profile' })).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(page.getByRole('button', { name: 'Profile menu' })).toBeFocused();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(
      true,
    );
  });
}

test('Super Admin can return from a module to the add user dialog', async ({ page }) => {
  await login(page, 'Super Admin', '/admin');
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('link', { name: 'Role permissions' }).click();
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('button', { name: 'User Management' }).click();
  await page.getByRole('button', { name: 'Add user', exact: true }).click();
  await expect(page).toHaveURL(/\/admin\?section=users&action=add$/);
  await expect(page.getByRole('dialog')).toBeVisible();
  await expect(page.getByLabel('Role', { exact: true }).locator('option')).toHaveCount(6);
});

test('Admin user management excludes Super Admin role and billing navigation', async ({ page }) => {
  await login(page, 'Admin', '/admin');
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await expect(
    page.getByRole('button', { name: 'Subscription management', exact: true }),
  ).toHaveCount(0);
  await page.getByRole('button', { name: 'User Management', exact: true }).click();
  await page.getByRole('button', { name: 'Add user', exact: true }).click();
  await expect(page.getByLabel('Role', { exact: true }).locator('option')).toHaveCount(5);
  await expect(
    page.getByLabel('Role', { exact: true }).locator('option[value="Super Admin"]'),
  ).toHaveCount(0);
  await expect(
    page.getByLabel('Role', { exact: true }).locator('option[value="Manager"]'),
  ).toHaveCount(1);
});

test('Super Admin creates tickets for selected customers and can assign all six roles', async ({
  page,
}) => {
  let submitted: unknown;
  await page.route('**/api/customers', (route) =>
    route.fulfill({
      json: [
        {
          id: '22222222-2222-2222-2222-222222222222',
          name: 'Acme',
          contact: 'acme@example.test',
          userId,
        },
      ],
    }),
  );
  await page.route('**/api/tickets', (route) => {
    if (route.request().method() === 'POST') {
      submitted = route.request().postDataJSON();
      return route.fulfill({ json: { id: 'ticket' } });
    }
    return route.fulfill({ json: [] });
  });
  await login(page, 'Super Admin', '/admin');
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('button', { name: 'User Management', exact: true }).click();
  await page.getByRole('button', { name: 'Add user', exact: true }).click();
  await expect(page.getByLabel('Role', { exact: true }).locator('option')).toHaveCount(6);
  await page.getByRole('button', { name: 'Cancel', exact: true }).click();
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('link', { name: 'Tickets', exact: true }).click();
  await page.getByRole('button', { name: 'Create ticket', exact: true }).click();
  await page
    .getByLabel('Customer', { exact: true })
    .selectOption('22222222-2222-2222-2222-222222222222');
  await page.getByLabel('Subject', { exact: true }).fill('Customer request');
  await page.getByLabel('Description', { exact: true }).fill('Created on behalf of Acme');
  await page.getByRole('button', { name: 'Submit ticket' }).click();
  await expect(page.getByRole('dialog')).not.toBeVisible();
  expect(submitted).toEqual({
    subject: 'Customer request',
    description: 'Created on behalf of Acme',
    customerId: '22222222-2222-2222-2222-222222222222',
  });
});

test('Admin cannot mutate a Super Admin row', async ({ page }) => {
  await login(page, 'Admin', '/admin');
  await page.route('**/api/admin/users?*', (route) =>
    route.fulfill({
      json: {
        items: [
          {
            id: 'super',
            userId: 'super',
            firstName: 'Protected',
            middleName: null,
            lastName: 'Owner',
            email: 'owner@example.test',
            mobileNumber: '+919876543210',
            isActive: true,
            emailVerified: true,
            mobileVerified: false,
            isDevelopmentMobileAccount: false,
            verificationPending: false,
            lockoutEnd: null,
            roles: ['Super Admin'],
            isManagedAccount: true,
            revision: 1,
          },
        ],
        page: 1,
        pageSize: 20,
        totalCount: 1,
      },
    }),
  );
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('button', { name: 'User Management', exact: true }).click();
  await page.getByRole('button', { name: 'View Users', exact: true }).click();
  await page.getByRole('button', { name: 'Refresh dashboard', exact: true }).click();
  await expect(page.getByRole('row').filter({ hasText: 'Protected Owner' })).toBeVisible();
  await expect(
    page.getByRole('button', { name: 'Update Protected Owner', exact: true }),
  ).toHaveCount(0);
  await expect(
    page.getByRole('button', { name: 'Delete Protected Owner (deactivate)', exact: true }),
  ).toHaveCount(0);
  await page.getByRole('button', { name: 'More actions for Protected Owner', exact: true }).click();
  await expect(
    page.getByRole('button', { name: 'Change password for Protected Owner', exact: true }),
  ).toHaveCount(0);
  await expect(
    page.getByRole('button', { name: 'View Protected Owner', exact: true }),
  ).toBeVisible();
});

for (const verified of [true, false]) {
  test(`Razorpay checkout ${verified ? 'updates access only after verification' : 'retains Free on rejected verification'}`, async ({
    page,
  }) => {
    let verificationCalls = 0;
    await page.addInitScript(() => {
      (window as unknown as { Razorpay: unknown }).Razorpay = class {
        constructor(private readonly options: { handler: (r: unknown) => void }) {}
        on(): void {}
        open(): void {
          this.options.handler({
            razorpay_order_id: 'order_test',
            razorpay_payment_id: 'pay_test',
            razorpay_signature: 'test-signature',
          });
        }
      };
    });
    const account = {
      subscriptionId: 'subscription',
      planId: 'free',
      planCode: 'FREE',
      planName: 'Free',
      status: 'Free',
      trialEndsAt: null,
      currentPeriodStart: null,
      currentPeriodEnd: null,
      cancelAtPeriodEnd: false,
      maxActiveSessions: 1,
      trialAvailable: false,
      scheduledPlanName: null,
      paymentsEnabled: true,
      paymentMessage: 'Razorpay test mode',
    };
    await page.route('**/api/billing/**', (route) => {
      const path = new URL(route.request().url()).pathname;
      if (path.endsWith('/me')) return route.fulfill({ json: account });
      if (path.endsWith('/catalog'))
        return route.fulfill({
          json: {
            paymentsEnabled: true,
            paymentMessage: 'Razorpay test mode',
            plans: [
              {
                id: 'professional',
                code: 'PROFESSIONAL',
                name: 'Professional',
                description: 'Professional account',
                tierOrder: 2,
                isActive: true,
                isPublic: true,
                version: 1,
                trialDays: 7,
                maxActiveSessions: 2,
                prices: [
                  { id: 'price', intervalMonths: 1, currency: 'INR', amount: 900, isActive: true },
                ],
              },
            ],
          },
        });
      if (path.endsWith('/quotes'))
        return route.fulfill({
          json: {
            id: 'quote',
            planName: 'Professional',
            currency: 'INR',
            creditAmount: 0,
            chargeAmount: 900,
            discountAmount: 0,
            taxAmount: 0,
            totalAmount: 900,
            expiresAt: new Date(Date.now() + 60000).toISOString(),
            paymentAvailable: true,
            message: 'Test mode',
          },
        });
      if (path.endsWith('/orders')) {
        expect(route.request().postDataJSON()).toEqual({ quoteId: 'quote' });
        return route.fulfill({
          json: { orderId: 'order_test', keyId: 'rzp_test_public', amount: 90000, currency: 'INR' },
        });
      }
      if (path.endsWith('/verify')) {
        verificationCalls++;
        expect(route.request().postDataJSON()).toEqual({
          orderId: 'order_test',
          paymentId: 'pay_test',
          signature: 'test-signature',
        });
        return verified
          ? route.fulfill({
              json: {
                ...account,
                status: 'Active',
                planId: 'professional',
                planCode: 'PROFESSIONAL',
                planName: 'Professional',
              },
            })
          : route.fulfill({ status: 400, json: { title: 'Payment verification rejected.' } });
      }
      return route.fulfill({ status: 404 });
    });
    await login(page, 'User', '/home');
    await page.getByRole('link', { name: 'My subscription', exact: true }).click();
    await page.getByRole('button', { name: 'Preview Professional Monthly' }).click();
    await page.getByRole('button', { name: 'Pay with Razorpay (test mode)', exact: true }).click();
    if (verified) {
      await expect(
        page.getByRole('heading', { name: 'Professional', exact: true, level: 2 }),
      ).toHaveCount(1);
      await expect(
        page.getByText('Test payment verified by the server. Subscription updated.', {
          exact: true,
        }),
      ).toBeVisible();
    } else {
      await expect(page.getByText('Payment verification rejected.', { exact: true })).toBeVisible();
      await expect(page.getByRole('heading', { name: 'Free', exact: true })).toBeVisible();
      await expect(
        page.getByRole('button', { name: 'Retry payment verification', exact: true }),
      ).toBeEnabled();
    }
    expect(verificationCalls).toBe(1);
  });
}
