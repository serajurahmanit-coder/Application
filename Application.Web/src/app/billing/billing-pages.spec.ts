import { RazorpayCheckout } from './razorpay-checkout.service';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../app.routes';
import { authInterceptor } from '../auth/auth.interceptor';
import { AuthPage } from '../pages/auth-page.component';
import { BillingAdminPage } from './billing-admin-page.component';
import { BillingAccount, BillingCatalog, BillingCoupon, BillingPlan } from './billing.models';
import { SubscriptionPage } from './subscription-page.component';
import { ToastService } from '../shared/toast.service';

const plan: BillingPlan = {
  id: 'professional',
  code: 'PROFESSIONAL',
  name: 'Professional',
  description: 'Professional package',
  tierOrder: 2,
  isActive: true,
  isPublic: true,
  version: 1,
  status: 'Published',
  trialDays: 7,
  maxActiveSessions: 2,
  prices: [{ id: 'monthly', amount: 900, currency: 'INR', intervalMonths: 1, isActive: true }],
};
const account: BillingAccount = {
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
  paymentMessage: 'Payments are not configured.',
};
const catalog: BillingCatalog = {
  plans: [plan],
  paymentsEnabled: false,
  paymentMessage: account.paymentMessage,
};

describe('Subscription pages', () => {
  let http: HttpTestingController;
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter(routes),
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  function toastTexts(): string[] {
    return TestBed.inject(ToastService)
      .toasts()
      .map((toast) => toast.text);
  }

  function dialog(harness: RouterTestingHarness): HTMLDialogElement {
    const element =
      harness.routeNativeElement!.querySelector<HTMLDialogElement>('.billing-dialog')!;
    element.showModal = () => element.setAttribute('open', '');
    element.close = () => element.removeAttribute('open');
    return element;
  }

  async function login(harness: RouterTestingHarness, role: string): Promise<void> {
    const page = await harness.navigateByUrl('/login', AuthPage);
    page.form.patchValue({ userId: 'alex', password: 'a-private-passphrase' });
    page.submit();
    http.expectOne('/api/auth/login').flush({
      accessToken: 'billing-jwt',
      accessTokenExpiresAt: new Date(Date.now() + 300000).toISOString(),
      refreshToken: 'billing-refresh',
      refreshTokenExpiresAt: new Date(Date.now() + 86400000).toISOString(),
      tokenType: 'Bearer',
    });
    http.expectOne('/api/auth/me').flush({ id: 'alex-id', userId: 'alex', roles: [role] });
    await harness.fixture.whenStable();
    if (role === 'Admin' || role === 'Super Admin') {
      http.expectOne('/api/admin/summary').flush({});
      http
        .expectOne('/api/admin/users?page=1&pageSize=20')
        .flush({ items: [], page: 1, pageSize: 20, totalCount: 0 });
      http
        .expectOne('/api/admin/activity?page=1&pageSize=20')
        .flush({ items: [], page: 1, pageSize: 20, totalCount: 0 });
    } else http.expectOne('/core/WeatherForecast').flush([]);
  }

  async function subscription(harness: RouterTestingHarness): Promise<SubscriptionPage> {
    const page = await harness.navigateByUrl('/subscription', SubscriptionPage);
    const request = http.expectOne('/api/billing/me');
    expect(request.request.headers.get('Authorization')).toBe('Bearer billing-jwt');
    request.flush(account);
    http.expectOne('/api/billing/catalog').flush(catalog);
    harness.detectChanges();
    dialog(harness);
    return page;
  }

  it('starts the no-card trial only after confirmation and preserves errors for retry', async () => {
    const harness = await RouterTestingHarness.create();
    await login(harness, 'User');
    const page = await subscription(harness);
    page.confirm('trial');
    page.close();
    http.expectNone('/api/billing/trial');
    page.confirm('trial');
    page.submit();
    const failed = http.expectOne('/api/billing/trial');
    expect(failed.request.body).toEqual({ withPaymentMethod: false });
    failed.flush({ title: 'Trial already claimed.' }, { status: 409, statusText: 'Conflict' });
    expect(toastTexts()).toContain('Trial already claimed.');
    expect(page.action()).toBe('trial');
    page.submit();
    http.expectOne('/api/billing/trial').flush({
      ...account,
      planName: 'Professional',
      status: 'Trialing',
      trialAvailable: false,
      maxActiveSessions: 2,
    });
    expect(page.account()?.status).toBe('Trialing');
    expect(page.action()).toBeNull();
    expect(page.quote()).toBeNull();
  });

  it('requests a server quote without a client amount and never treats it as a payment', async () => {
    const harness = await RouterTestingHarness.create();
    await login(harness, 'User');
    const page = await subscription(harness);
    page.coupon.setValue(' SAVE10 ');
    page.preview(plan.prices[0]);
    harness.detectChanges();
    expect(
      harness.routeNativeElement!.querySelector<HTMLInputElement>('#coupon-code')!.readOnly,
    ).toBe(true);
    const request = http.expectOne('/api/billing/quotes');
    expect(request.request.body).toEqual({ planPriceId: 'monthly', couponCode: 'SAVE10' });
    request.flush({
      id: 'quote',
      planName: 'Professional',
      currency: 'INR',
      creditAmount: 0,
      chargeAmount: 900,
      discountAmount: 90,
      taxAmount: null,
      totalAmount: 810,
      expiresAt: new Date().toISOString(),
      paymentAvailable: false,
      message: 'Estimate only. Gateway not configured.',
    });
    expect(page.account()?.status).toBe('Free');
    expect(page.quote()?.totalAmount).toBe(810);
    harness.detectChanges();
    expect(harness.routeNativeElement?.textContent).toContain('Tax');
    expect(harness.routeNativeElement?.textContent).toContain('Not configured');
    const checkout = Array.from(harness.routeNativeElement!.querySelectorAll('button')).find(
      (button) => button.textContent?.includes('Checkout unavailable'),
    );
    expect(checkout?.disabled).toBe(true);
    expect(
      harness.routeNativeElement!.querySelector<HTMLInputElement>('#coupon-code')!.readOnly,
    ).toBe(false);
    http.expectNone((req) => req.url.includes('checkout'));
    page.load();
    expect(page.quote()).toBeNull();
    http.expectOne('/api/billing/me').flush(account);
    http.expectOne('/api/billing/catalog').flush(catalog);
  });

  it('redirects anonymous subscription visits without fetching private billing data', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/subscription', AuthPage);
    http.expectNone((req) => req.url.startsWith('/api/billing/'));
    expect(harness.routeNativeElement?.textContent).toContain('Sign in');
  });

  it('paginates user subscriptions and preserves the loaded page on errors', async () => {
    const harness = await RouterTestingHarness.create();
    await login(harness, 'Super Admin');
    const page = await harness.navigateByUrl('/admin/subscriptions', BillingAdminPage);
    http.expectOne('/api/admin/billing/plans').flush([plan]);
    page.changeTab('subscriptions');
    const entries = Array.from({ length: 50 }, (_, index) => ({
      userId: `user-${index}`,
      displayName: `User ${index}`,
      planName: 'Free',
      status: 'Free',
      trialEndsAt: null,
      currentPeriodEnd: null,
    }));
    http.expectOne('/api/admin/billing/subscriptions?page=1&pageSize=50').flush(entries);
    page.load(2);
    http
      .expectOne('/api/admin/billing/subscriptions?page=2&pageSize=50')
      .flush({ title: 'Temporarily unavailable.' }, { status: 503, statusText: 'Unavailable' });
    expect(page.subscriptionPage()).toBe(1);
    expect(page.subscriptions()).toHaveLength(50);
    expect(page.error()).toBe(
      'The server could not complete your request. Please try again later.',
    );
    page.load(2);
    http.expectOne('/api/admin/billing/subscriptions?page=2&pageSize=50').flush([]);
    expect(page.subscriptionPage()).toBe(2);
    harness.detectChanges();
    const next = Array.from(harness.routeNativeElement!.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Next page'),
    );
    expect(next?.disabled).toBe(true);
  });

  it('protects administrator billing routes from general users', async () => {
    const harness = await RouterTestingHarness.create();
    await login(harness, 'User');
    await harness.navigateByUrl('/admin/subscriptions');
    http.expectNone((req) => req.url.startsWith('/api/admin/billing'));
    expect(harness.routeNativeElement?.textContent).not.toContain('Subscription management');
  });

  it.each([
    ['plans', 'plan'],
    ['coupons', 'coupon'],
  ] as const)(
    'opens the %s add dialog from drawer navigation without saving',
    async (section, editor) => {
      const harness = await RouterTestingHarness.create();
      await login(harness, 'Super Admin');
      const page = await harness.navigateByUrl(
        `/admin/subscriptions?section=${section}&action=add`,
        BillingAdminPage,
      );
      harness.detectChanges();
      dialog(harness);
      http.expectOne(`/api/admin/billing/${section}`).flush([]);
      expect(page.tab()).toBe(section);
      expect(page.editor()).toBe(editor);
      expect(page.loading()).toBe(false);
      page.close();
      await harness.fixture.whenStable();
      http.expectNone((req) => req.method === 'POST');
      http.expectOne(`/api/admin/billing/${section}`).flush([]);
      expect(page.editor()).toBeNull();
      await harness.navigateByUrl(
        `/admin/subscriptions?section=${section}&action=add`,
        BillingAdminPage,
      );
      http.expectOne(`/api/admin/billing/${section}`).flush([]);
      expect(page.editor()).toBe(editor);
    },
  );

  it('uses the shared hamburger to support dedicated section pages without tabs or a back button', async () => {
    const harness = await RouterTestingHarness.create();
    await login(harness, 'Super Admin');
    const page = await harness.navigateByUrl(
      '/admin/subscriptions?section=coupons',
      BillingAdminPage,
    );
    http.expectOne('/api/admin/billing/coupons').flush([]);
    harness.detectChanges();
    expect(harness.routeNativeElement!.querySelector('h1')!.textContent?.trim()).toBe(
      'View coupons',
    );
    expect(harness.routeNativeElement!.querySelector('app-admin-navigation')).not.toBeNull();
    expect(harness.routeNativeElement!.querySelector('.billing-tabs')).toBeNull();
    expect(harness.routeNativeElement!.textContent).not.toContain('Back to administration');
    const samePage = await harness.navigateByUrl(
      '/admin/subscriptions?section=plans',
      BillingAdminPage,
    );
    expect(samePage).toBe(page);
    http.expectOne('/api/admin/billing/plans').flush([plan]);
    harness.detectChanges();
    expect(harness.routeNativeElement!.querySelector('h1')!.textContent?.trim()).toBe('View plans');
  });

  it('saves versioned plan edits and retains an explicit concurrency conflict in the editor', async () => {
    const harness = await RouterTestingHarness.create();
    await login(harness, 'Super Admin');
    const page = await harness.navigateByUrl('/admin/subscriptions', BillingAdminPage);
    http.expectOne('/api/admin/billing/plans').flush([plan]);
    harness.detectChanges();
    dialog(harness);
    page.open('plan', plan);
    page.close();
    http.expectNone((req) => req.method === 'PUT');
    page.open('plan', plan);
    page.form.controls.name.setValue('Professional Plus');
    page.save();
    const request = http.expectOne('/api/admin/billing/plans/professional');
    expect(request.request.headers.get('Authorization')).toBe('Bearer billing-jwt');
    expect(request.request.body.version).toBe(1);
    expect(request.request.body.name).toBe('Professional Plus');
    request.flush(
      { title: 'Plan changed. Refresh and retry.' },
      { status: 409, statusText: 'Conflict' },
    );
    expect(toastTexts()).toContain('Plan changed. Refresh and retry.');
    expect(page.editor()).toBe('plan');
    expect(page.form.controls.name.value).toBe('Professional Plus');
    expect(page.saving()).toBe(false);
  });

  it('names the invalid plan code field in a toast instead of a generic message', async () => {
    const harness = await RouterTestingHarness.create();
    await login(harness, 'Super Admin');
    const page = await harness.navigateByUrl('/admin/subscriptions', BillingAdminPage);
    http.expectOne('/api/admin/billing/plans').flush([plan]);
    harness.detectChanges();
    dialog(harness);
    page.open('plan');
    page.form.patchValue({ code: 'test plan', name: 'Test', description: 'Testing' });
    page.save();
    http.expectNone((req) => req.method === 'POST');
    expect(toastTexts().join(' ')).toContain('Plan code: use uppercase letters');
    page.form.controls.code.setValue('TEST_PLAN');
    page.save();
    http.expectOne('/api/admin/billing/plans').flush({});
    expect(toastTexts()).toContain('Saved successfully.');
    http.expectOne('/api/admin/billing/plans').flush([plan]);
  });

  it('validates fixed INR coupon caps and preserves currency on create and edit', async () => {
    const harness = await RouterTestingHarness.create();
    await login(harness, 'Super Admin');
    const page = await harness.navigateByUrl('/admin/subscriptions', BillingAdminPage);
    http.expectOne('/api/admin/billing/plans').flush([plan]);
    harness.detectChanges();
    dialog(harness);
    page.changeTab('coupons');
    http.expectOne('/api/admin/billing/coupons').flush([]);
    page.open('coupon');
    page.form.patchValue({
      code: 'Newyear20',
      discountType: 'FixedAmount',
      value: 20,
      maxPerUser: 6,
      maxRedemptions: 5,
      startsAt: '2026-12-09T11:33',
      endsAt: '2026-12-10T11:34',
    });
    page.save();
    expect(toastTexts().join(' ')).toContain('cannot exceed the overall redemption limit');
    http.expectNone((req) => req.method === 'POST');
    page.form.controls.maxRedemptions.setValue(null);
    page.save();
    const create = http.expectOne('/api/admin/billing/coupons');
    expect(create.request.body).toMatchObject({
      code: 'Newyear20',
      discountType: 'FixedAmount',
      currency: 'INR',
      value: 20,
      maxPerUser: 6,
      maxRedemptions: null,
      startsAt: new Date('2026-12-09T11:33').toISOString(),
      endsAt: new Date('2026-12-10T11:34').toISOString(),
    });
    const coupon: BillingCoupon = {
      ...create.request.body,
      id: 'fixed',
      code: 'NEWYEAR20',
      version: 1,
      isActive: false,
    };
    create.flush(coupon);
    http.expectOne('/api/admin/billing/coupons').flush([coupon]);
    page.open('coupon', null, coupon);
    page.form.controls.value.setValue(20.555);
    page.save();
    http.expectNone((req) => req.method === 'PUT');
    page.form.controls.value.setValue(20.5);
    page.form.controls.maxRedemptions.setValue(6);
    page.save();
    const edit = http.expectOne('/api/admin/billing/coupons/fixed');
    expect(edit.request.body).toMatchObject({
      currency: 'INR',
      value: 20.5,
      version: 1,
      maxRedemptions: 6,
    });
    edit.flush({});
    http.expectOne('/api/admin/billing/coupons').flush([]);
  });

  it('creates valid coupons and activation uses the current version', async () => {
    const harness = await RouterTestingHarness.create();
    await login(harness, 'Super Admin');
    const page = await harness.navigateByUrl('/admin/subscriptions', BillingAdminPage);
    http.expectOne('/api/admin/billing/plans').flush([plan]);
    harness.detectChanges();
    dialog(harness);
    page.changeTab('coupons');
    http.expectOne('/api/admin/billing/coupons').flush([]);
    page.open('coupon');
    page.form.patchValue({ code: 'SAVE10', discountType: 'Percentage', value: 110 });
    page.save();
    expect(toastTexts().join(' ')).toContain('100');
    http.expectNone((req) => req.method === 'POST');
    page.form.controls.value.setValue(10);
    page.save();
    const request = http.expectOne('/api/admin/billing/coupons');
    expect(request.request.body.currency).toBeNull();
    expect(request.request.body.value).toBe(10);
    request.flush({});
    const coupon: BillingCoupon = {
      id: 'coupon',
      code: 'SAVE10',
      discountType: 'Percentage',
      value: 10,
      currency: null,
      startsAt: new Date().toISOString(),
      endsAt: null,
      maxRedemptions: null,
      maxPerUser: 1,
      isActive: true,
      version: 1,
    };
    http.expectOne('/api/admin/billing/coupons').flush([coupon]);
    page.open('activation', null, coupon);
    page.save();
    const activation = http.expectOne('/api/admin/billing/coupons/coupon/activation');
    expect(activation.request.body).toEqual({ isActive: false, version: 1 });
    activation.flush({});
    http
      .expectOne('/api/admin/billing/coupons')
      .flush([{ ...coupon, isActive: false, version: 2 }]);
    expect(page.coupons()[0].isActive).toBe(false);
  });

  it('denies billing administration to Admin while retaining user-management landing', async () => {
    const harness = await RouterTestingHarness.create();
    await login(harness, 'Admin');
    await harness.navigateByUrl('/admin/subscriptions');
    http.expectNone((req) => req.url.startsWith('/api/admin/billing'));
    expect(harness.routeNativeElement?.textContent).not.toContain('Subscription management');
  });
  it('activates checkout only after successful server verification', async () => {
    const harness = await RouterTestingHarness.create();
    await login(harness, 'User');
    const page = await subscription(harness);
    page.catalog.set({ ...catalog, paymentsEnabled: true });
    page.quote.set({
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
    });
    const gateway = vi
      .spyOn(TestBed.inject(RazorpayCheckout), 'open')
      .mockResolvedValue({ orderId: 'order', paymentId: 'payment', signature: 'signature' });
    const pending = page.checkout();
    const request = http.expectOne('/api/billing/checkout/orders');
    expect(request.request.body).toEqual({ quoteId: 'quote' });
    request.flush({ orderId: 'order', keyId: 'rzp_test_key', amount: 90000, currency: 'INR' });
    for (let i = 0; i < 5; i++) await Promise.resolve();
    const verification = http.expectOne('/api/billing/checkout/verify');
    expect(verification.request.body).toEqual({
      orderId: 'order',
      paymentId: 'payment',
      signature: 'signature',
    });
    expect(page.account()?.status).toBe('Free');
    verification.flush({ ...account, status: 'Active', planName: 'Professional' });
    await pending;
    expect(page.account()?.status).toBe('Active');
    expect(page.quote()).toBeNull();
    expect(toastTexts()).toContain('Test payment verified by the server. Subscription updated.');
    gateway.mockRestore();
  });
  it('retains current subscription after payment verification fails', async () => {
    const harness = await RouterTestingHarness.create();
    await login(harness, 'User');
    const page = await subscription(harness);
    page.catalog.set({ ...catalog, paymentsEnabled: true });
    page.quote.set({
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
    });
    const gateway = vi
      .spyOn(TestBed.inject(RazorpayCheckout), 'open')
      .mockResolvedValue({ orderId: 'order', paymentId: 'payment', signature: 'bad' });
    const pending = page.checkout();
    http
      .expectOne('/api/billing/checkout/orders')
      .flush({ orderId: 'order', keyId: 'rzp_test_key', amount: 90000, currency: 'INR' });
    for (let i = 0; i < 5; i++) await Promise.resolve();
    http
      .expectOne('/api/billing/checkout/verify')
      .flush({ title: 'Signature rejected.' }, { status: 400, statusText: 'Bad Request' });
    await pending;
    expect(page.account()?.status).toBe('Free');
    expect(page.quote()?.id).toBe('quote');
    expect(page.saving()).toBe(false);
    expect(toastTexts()).toContain('Signature rejected.');
    gateway.mockRestore();
  });

  it('retries pending capture using the original payment without a second checkout order', async () => {
    const harness = await RouterTestingHarness.create();
    await login(harness, 'User');
    const page = await subscription(harness);
    page.pendingPayment.set({ orderId: 'order', paymentId: 'payment', signature: 'signature' });
    const retry = page.retryVerification();
    const request = http.expectOne('/api/billing/checkout/verify');
    expect(request.request.body).toEqual({
      orderId: 'order',
      paymentId: 'payment',
      signature: 'signature',
    });
    request.flush({ title: 'Capture pending.' }, { status: 409, statusText: 'Conflict' });
    await retry;
    expect(page.account()?.status).toBe('Free');
    expect(page.pendingPayment()?.paymentId).toBe('payment');
    const success = page.retryVerification();
    http.expectOne('/api/billing/checkout/verify').flush({ ...account, status: 'Active' });
    await success;
    expect(page.account()?.status).toBe('Active');
    expect(page.pendingPayment()).toBeNull();
    http.expectNone('/api/billing/checkout/orders');
  });
});
