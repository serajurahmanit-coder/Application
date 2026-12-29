import { expect, test, type Page } from '@playwright/test';

const initialPlan = {
  id: 'professional',
  code: 'PROFESSIONAL',
  name: 'Professional',
  description: 'Professional account package',
  tierOrder: 2,
  isActive: true,
  isPublic: true,
  version: 1,
  status: 'Published',
  trialDays: 7,
  maxActiveSessions: 2,
  prices: [{ id: 'price', intervalMonths: 1, currency: 'INR', amount: 900, isActive: true }],
};
const initialAccount = {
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
  trialAvailable: true,
  scheduledPlanName: null,
  paymentsEnabled: false,
  paymentMessage: 'Payments are not configured. No charges will be made.',
};

async function expectCompactRow(page: Page, regionName: string, rowName: string) {
  const row = page
    .getByRole('region', { name: regionName })
    .getByRole('row')
    .filter({ hasText: rowName });
  const trigger = row.locator('button.user-action-icon');
  await expect(trigger).toHaveCount(1);
  await expect(trigger.locator('svg')).toHaveCount(1);
  await expect(trigger).toHaveAttribute('title', 'More actions');
  expect(
    await row.evaluate((element) => {
      const badge = element.querySelector<HTMLElement>('.billing-status')!;
      const button = element.querySelector<HTMLElement>('button.user-action-icon')!;
      const cell = button.parentElement!.getBoundingClientRect();
      const box = button.getBoundingClientRect();
      const text = document.createRange();
      text.selectNodeContents(badge);
      return {
        badgeLines: text.getClientRects().length,
        actionFits: box.left >= cell.left && box.right <= cell.right,
      };
    }),
  ).toEqual({ badgeLines: 1, actionFits: true });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
}

async function login(page: Page, role: 'User' | 'Super Admin'): Promise<void> {
  await page.route('**/api/auth/login', (route) =>
    route.fulfill({
      json: {
        accessToken: 'billing-browser-token',
        accessTokenExpiresAt: new Date(Date.now() + 300000).toISOString(),
        refreshToken: 'billing-browser-refresh',
        refreshTokenExpiresAt: new Date(Date.now() + 86400000).toISOString(),
        tokenType: 'Bearer',
      },
    }),
  );
  await page.route('**/api/auth/me', (route) =>
    route.fulfill({
      json: { id: 'alex', userId: 'alex', firstName: 'Alex', lastName: 'Smith', roles: [role] },
    }),
  );
  await page.route('**/core/WeatherForecast', (route) => route.fulfill({ json: [] }));
  await page.goto('/login');
  await page.getByLabel('Email or user ID', { exact: true }).fill('alex');
  await page.getByLabel('Password', { exact: true }).fill('Private-development-password!');
  await page.getByRole('button', { name: 'Sign in to Workspace' }).click();
  await expect(page).toHaveURL(role === 'Super Admin' ? /\/admin$/ : /\/home$/);
}

test('subscription trial requires confirmation and quote cannot create a fake payment', async ({
  page,
}) => {
  let trialCalls = 0;
  let quoteCalls = 0;
  let account = { ...initialAccount };
  await page.route('**/api/billing/**', async (route) => {
    expect(route.request().headers()['authorization']).toBe('Bearer billing-browser-token');
    const path = new URL(route.request().url()).pathname;
    if (path.endsWith('/catalog'))
      return route.fulfill({
        json: {
          plans: [initialPlan],
          paymentsEnabled: false,
          paymentMessage: initialAccount.paymentMessage,
        },
      });
    if (path.endsWith('/me')) return route.fulfill({ json: account });
    if (path.endsWith('/trial')) {
      trialCalls++;
      expect(route.request().postDataJSON()).toEqual({ withPaymentMethod: false });
      account = {
        ...account,
        planId: 'professional',
        planCode: 'PROFESSIONAL',
        planName: 'Professional',
        status: 'Trialing',
        trialAvailable: false,
        maxActiveSessions: 2,
      };
      return route.fulfill({ json: account });
    }
    if (path.endsWith('/quotes')) {
      quoteCalls++;
      expect(route.request().postDataJSON()).toEqual({
        planPriceId: 'price',
        couponCode: 'SAVE10',
      });
      return route.fulfill({
        json: {
          id: 'quote',
          planName: 'Professional',
          currency: 'INR',
          creditAmount: 0,
          chargeAmount: 900,
          discountAmount: 90,
          taxAmount: null,
          totalAmount: 810,
          expiresAt: new Date(Date.now() + 600000).toISOString(),
          paymentAvailable: false,
          message: 'Estimate only. Live checkout is not configured.',
        },
      });
    }
    return route.fulfill({ status: 501, json: { title: 'Checkout not configured.' } });
  });
  await login(page, 'User');
  await page.getByRole('link', { name: 'My subscription', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'My subscription' })).toBeVisible();
  await expect(
    page.getByRole('button', { name: 'Trial with automatic renewal (not configured)' }),
  ).toBeDisabled();
  await page.getByRole('button', { name: 'Start 7-day Professional trial' }).click();
  const dialog = page.getByRole('dialog', { name: 'Start Professional trial' });
  await expect(dialog).toBeVisible();
  await dialog.getByRole('button', { name: 'Cancel', exact: true }).click();
  expect(trialCalls).toBe(0);
  await page.getByRole('button', { name: 'Start 7-day Professional trial' }).click();
  await dialog.getByRole('button', { name: 'Confirm', exact: true }).click();
  await expect(dialog).not.toBeVisible();
  await expect(page.getByText('Trialing', { exact: true })).toBeVisible();
  expect(trialCalls).toBe(1);
  await expect(page.getByRole('button', { name: 'Start 7-day Professional trial' })).toHaveCount(0);
  await page.getByLabel('Coupon code (optional)').fill('SAVE10');
  await page.getByRole('button', { name: 'Preview Professional Monthly' }).click();
  await expect(page.getByRole('heading', { name: 'Professional pricing estimate' })).toBeVisible();
  expect(quoteCalls).toBe(1);
  await expect(page.getByRole('button', { name: /Checkout unavailable/ })).toBeDisabled();
  await expect(page.getByText('Not configured', { exact: true })).toBeVisible();
  await expect(page.getByText('Trialing', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Refresh subscription' })).toHaveCSS(
    'font-size',
    '12px',
  );
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});

test('administrator manages versioned plans, prices and coupons through cancel-safe popups', async ({
  page,
}) => {
  test.setTimeout(60000);
  let plans = [
    { ...initialPlan },
    {
      ...initialPlan,
      id: 'free',
      code: 'FREE',
      name: 'Free',
      description: 'Free plan',
      prices: [],
    },
  ];
  let writes = 0;
  let failPrice = true;
  const coupons: {
    id: string;
    code: string;
    discountType: string;
    value: number;
    currency: string | null;
    startsAt: string;
    endsAt: null;
    maxRedemptions: null;
    maxPerUser: number;
    isActive: boolean;
    version: number;
  }[] = [];
  await page.route('**/api/admin/**', async (route) => {
    const path = new URL(route.request().url()).pathname;
    const method = route.request().method();
    if (!path.includes('/billing/')) {
      if (path.endsWith('/summary')) return route.fulfill({ json: {} });
      return route.fulfill({ json: { items: [], page: 1, pageSize: 20, totalCount: 0 } });
    }
    expect(route.request().headers()['authorization']).toBe('Bearer billing-browser-token');
    if (method === 'GET')
      return route.fulfill({
        json: path.endsWith('/plans') ? plans : path.endsWith('/coupons') ? coupons : [],
      });
    writes++;
    const body = route.request().postDataJSON();
    if (path.endsWith('/prices')) {
      expect(body.currency).toBe('INR');
      expect(body.intervalMonths).toBe(3);
      expect(body.version).toBe(plans[0].version);
      if (failPrice) {
        failPrice = false;
        return route.fulfill({ status: 409, json: { title: 'Plan changed. Refresh and retry.' } });
      }
      plans = [
        {
          ...plans[0],
          prices: [
            ...plans[0].prices,
            {
              id: 'quarterly',
              amount: body.amount,
              currency: 'INR',
              intervalMonths: 3,
              isActive: true,
            },
          ],
          version: plans[0].version + 1,
        },
      ];
      return route.fulfill({ json: plans[0] });
    }
    if (path.endsWith('/activation')) {
      expect(body.version).toBe(plans[0].version);
      plans = [{ ...plans[0], isActive: body.isActive, version: plans[0].version + 1 }];
      return route.fulfill({ json: plans[0] });
    }
    if (path.endsWith('/coupons')) {
      const created = { ...body, id: `coupon-${coupons.length}`, isActive: true, version: 1 };
      coupons.push(created);
      return route.fulfill({ json: created });
    }
    if (path.endsWith('/publish')) {
      plans = [{ ...plans[0], status: 'Published' }];
      return route.fulfill({ json: plans[0] });
    }
    return route.fulfill({ json: plans[0] });
  });
  await login(page, 'Super Admin');
  for (const entry of [
    'Add plan',
    'Add coupon',
    'View coupons',
    'User subscriptions',
    'View plans',
  ]) {
    await page.getByRole('button', { name: 'Administration menu' }).click();
    const disclosure = page.getByRole('button', { name: 'Subscription management', exact: true });
    if ((await disclosure.getAttribute('aria-expanded')) === 'false') await disclosure.click();
    await expect(disclosure).toHaveAttribute('aria-expanded', 'true');
    await page.getByRole('link', { name: entry, exact: true }).click();
    await expect(
      page.getByRole('heading', {
        name: entry === 'Add plan' ? 'View plans' : entry === 'Add coupon' ? 'View coupons' : entry,
        exact: true,
      }),
    ).toBeVisible();
    await expect(page.getByRole('link', { name: 'Back to administration' })).toHaveCount(0);
    await expect(
      page.getByRole('navigation', { name: 'Subscription management sections' }),
    ).toHaveCount(0);
    if (entry.startsWith('Add')) {
      const addDialog = page.getByRole('dialog');
      await expect(addDialog).toBeVisible();
      await expect(addDialog.getByRole('heading', { name: entry, exact: true })).toBeVisible();
      await addDialog.getByRole('button', { name: 'Cancel', exact: true }).click();
      expect(writes).toBe(0);
    } else {
      await expect(
        page.getByRole('region', {
          name:
            entry === 'View plans'
              ? 'Subscription plans'
              : entry === 'View coupons'
                ? 'Discount coupons'
                : 'User subscriptions',
          exact: true,
        }),
      ).toBeVisible();
    }
  }
  await expectCompactRow(page, 'Subscription plans', 'Professional');
  await expectCompactRow(page, 'Subscription plans', 'Free');
  const freeActions = page.getByRole('button', { name: 'More actions for plan Free' });
  const planActions = page.getByRole('button', { name: 'More actions for plan Professional' });
  await freeActions.click();
  await expect(page.getByRole('button', { name: 'Deactivate Free' })).toBeDisabled();
  await expect(page.getByRole('button', { name: 'Add price for Free' })).toHaveCount(0);
  await planActions.click();
  await expect(freeActions).toHaveAttribute('aria-expanded', 'false');
  await expect(planActions).toHaveAttribute('aria-expanded', 'true');
  await expect(page.locator('.user-actions-popover:popover-open')).toBeInViewport({ ratio: 1 });
  await page.keyboard.press('Escape');
  await expect(planActions).toHaveAttribute('aria-expanded', 'false');
  await expect(planActions).toBeFocused();
  await planActions.click();
  await page.getByRole('button', { name: 'Publish Professional', exact: true }).click();
  await expect(page.getByRole('dialog')).toBeVisible();
  await page.getByRole('dialog').getByRole('button', { name: 'Cancel', exact: true }).click();
  await planActions.click();
  await page.getByRole('button', { name: 'Edit Professional', exact: true }).click();
  const editor = page.getByRole('dialog');
  await expect(editor.getByLabel('Plan code', { exact: true })).toHaveAttribute('readonly', '');
  await editor.getByRole('button', { name: 'Cancel', exact: true }).click();
  expect(writes).toBe(0);
  await planActions.click();
  await page.getByRole('button', { name: 'Add price for Professional' }).click();
  await editor.getByLabel('Billing cycle').selectOption({ label: 'Quarterly' });
  await editor.getByLabel('Full-cycle amount (INR)').fill('2400');
  await editor.getByRole('button', { name: 'Save changes' }).click();
  await expect(page.getByRole('alert').filter({ hasText: 'Plan changed.' })).toBeVisible();
  await expect(editor.getByLabel('Full-cycle amount (INR)')).toHaveValue('2400');
  await editor.getByRole('button', { name: 'Save changes' }).click();
  await expect(editor).not.toBeVisible();
  await expect(page.getByText(/Quarterly \(offered\)/)).toBeVisible();
  await planActions.click();
  await page.getByRole('button', { name: 'Deactivate Professional', exact: true }).click();
  await editor.getByRole('button', { name: 'Save changes' }).click();
  await planActions.click();
  await expect(
    page.getByRole('button', { name: 'Activate Professional', exact: true }),
  ).toBeVisible();
  await page.keyboard.press('Escape');
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('link', { name: 'Add coupon', exact: true }).click();
  await editor.getByLabel('Coupon code', { exact: true }).fill('SAVE10');
  await editor.getByLabel('Discount value', { exact: true }).fill('10');
  await editor.getByRole('button', { name: 'Save changes' }).click();
  await expect(editor).not.toBeVisible();
  await expect(page.getByRole('cell', { name: 'SAVE10', exact: true })).toBeVisible();
  await expect(page.getByRole('cell', { name: '10%', exact: true })).toBeVisible();
  await expectCompactRow(page, 'Discount coupons', 'SAVE10');
  const couponActions = page.getByRole('button', { name: 'More actions for coupon SAVE10' });
  for (const action of ['Edit coupon SAVE10', 'Deactivate coupon SAVE10']) {
    await couponActions.click();
    await expect(couponActions).toHaveAttribute('aria-expanded', 'true');
    await expect(page.locator('.user-actions-popover:popover-open')).toBeInViewport({ ratio: 1 });
    await page.getByRole('button', { name: action, exact: true }).click();
    await expect(editor).toBeVisible();
    await editor.getByRole('button', { name: 'Cancel', exact: true }).click();
  }
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('link', { name: 'Add coupon', exact: true }).click();
  await editor.getByLabel('Coupon code', { exact: true }).fill('Newyear20');
  await editor.getByLabel('Discount type', { exact: true }).selectOption('FixedAmount');
  await editor.getByLabel('Discount value', { exact: true }).fill('20');
  await editor.getByLabel('Maximum uses per user', { exact: true }).fill('6');
  await editor.getByLabel('Overall redemption limit (optional)', { exact: true }).fill('5');
  const writesBeforeInvalid = writes;
  await editor.getByRole('button', { name: 'Save changes' }).click();
  await expect(
    page.getByRole('alert').filter({ hasText: 'cannot exceed the overall redemption limit' }),
  ).toBeVisible();
  expect(writes).toBe(writesBeforeInvalid);
  await editor.getByLabel('Overall redemption limit (optional)', { exact: true }).fill('');
  const couponRequest = page.waitForRequest(
    (request) =>
      request.method() === 'POST' && request.url().endsWith('/api/admin/billing/coupons'),
  );
  await editor.getByRole('button', { name: 'Save changes' }).click();
  expect((await couponRequest).postDataJSON()).toMatchObject({
    discountType: 'FixedAmount',
    value: 20,
    currency: 'INR',
    maxPerUser: 6,
    maxRedemptions: null,
  });
  await expect(editor).not.toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  await page.getByRole('button', { name: 'Administration menu' }).click();
  await page.getByRole('button', { name: 'User Management', exact: true }).click();
  await page.getByRole('button', { name: 'View Users', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'User directory', exact: true })).toBeVisible();
  for (const destination of ['Activity tracking', 'Add user']) {
    await page.getByRole('button', { name: 'Administration menu' }).click();
    await page.getByRole('button', { name: 'Subscription management', exact: true }).click();
    await page.getByRole('link', { name: 'View coupons', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'View coupons', exact: true })).toBeVisible();
    await page.getByRole('button', { name: 'Administration menu' }).click();
    if (destination === 'Add user')
      await page.getByRole('button', { name: 'User Management', exact: true }).click();
    await page.getByRole('button', { name: destination, exact: true }).click();
    await expect(page.getByRole('heading', { name: destination, exact: true })).toBeVisible();
  }
});
