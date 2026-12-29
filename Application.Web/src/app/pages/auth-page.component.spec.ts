import { TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router } from '@angular/router';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../app.routes';
import { authInterceptor } from '../auth/auth.interceptor';
import { AuthPage } from './auth-page.component';
import { VerifyEmailPage } from './verify-email-page.component';

describe('Authentication pages', () => {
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

  it('redirects an anonymous home visitor to login', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/home', AuthPage);
    expect(TestBed.inject(Router).url).toBe('/login');
    expect(harness.routeNativeElement?.textContent).toContain('Welcome back.');
  });

  it('validates signup, then verifies the emailed code before sign in', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl('/signup', AuthPage);
    page.form.patchValue({
      firstName: 'Alex',
      lastName: 'Smith',
      email: 'not-an-email',
      mobileNumber: '12345',
      password: 'a-private-passphrase',
      confirmPassword: 'different',
    });
    page.submit();
    http.expectNone('/api/auth/signup');
    expect(page.invalid('email')).toBe(true);
    expect(page.invalid('mobileNumber')).toBe(true);
    expect(page.invalid('confirmPassword')).toBe(true);
    page.form.patchValue({
      email: ' alex@example.com ',
      mobileNumber: '+91 98765-43210',
      confirmPassword: 'a-private-passphrase',
    });
    page.submit();
    const signup = http.expectOne('/api/auth/signup');
    expect(signup.request.body).toEqual({
      firstName: 'Alex',
      middleName: null,
      lastName: 'Smith',
      email: 'alex@example.com',
      mobileNumber: '+91 98765-43210',
      password: 'a-private-passphrase',
      confirmPassword: 'a-private-passphrase',
    });
    signup.flush(
      { email: 'alex@example.com', codeExpiresAt: new Date().toISOString() },
      { status: 202, statusText: 'Accepted' },
    );
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/verify-email');
    const verify = harness.routeDebugElement!.componentInstance as VerifyEmailPage;
    expect(verify.form.controls.email.value).toBe('alex@example.com');
    expect(verify.cooldown()).toBe(60);
    verify.resend();
    http.expectNone('/api/auth/resend-verification');
    verify.form.controls.code.setValue('12345');
    verify.verify();
    http.expectNone('/api/auth/verify-email');
    verify.form.controls.code.setValue('123456');
    verify.verify();
    const request = http.expectOne('/api/auth/verify-email');
    expect(request.request.body).toEqual({ email: 'alex@example.com', code: '123456' });
    request.flush(null, { status: 204, statusText: 'No Content' });
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/login?verified=1');
    expect(harness.routeNativeElement?.textContent).toContain('Email verified');
  });

  it('requires valid first and last names before signup, with middle name optional', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl('/signup', AuthPage);
    page.form.patchValue({
      email: 'alex@example.com',
      mobileNumber: '+919876543210',
      password: 'a-private-passphrase',
      confirmPassword: 'a-private-passphrase',
      firstName: 'Alex2',
      lastName: 'Smith',
    });
    page.submit();
    http.expectNone('/api/auth/signup');
    expect(page.invalid('firstName')).toBe(true);
    page.form.patchValue({ firstName: 'Alex', lastName: '   ' });
    page.submit();
    http.expectNone('/api/auth/signup');
    expect(page.invalid('lastName')).toBe(true);
    page.form.patchValue({ firstName: ' Jose\u0301 ', middleName: ' ', lastName: " O'Neill " });
    page.submit();
    const request = http.expectOne('/api/auth/signup');
    expect(request.request.body).toMatchObject({
      firstName: 'Jos\u00e9',
      middleName: null,
      lastName: "O'Neill",
    });
    expect(request.request.body).not.toHaveProperty('userId');
    request.flush(
      { email: 'alex@example.com', codeExpiresAt: new Date().toISOString() },
      { status: 202, statusText: 'Accepted' },
    );
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/verify-email');
  });

  it('sends unverified logins to verification and lets the user resend a code', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl('/login', AuthPage);
    page.form.patchValue({ userId: 'alex@example.com', password: 'a-private-passphrase' });
    page.submit();
    http
      .expectOne('/api/auth/login')
      .flush(
        { title: 'Verify your email address before signing in.' },
        { status: 403, statusText: 'Forbidden' },
      );
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/verify-email');
    expect(harness.routeNativeElement?.textContent).toContain("Your email isn't verified yet");
    const verify = harness.routeDebugElement!.componentInstance as VerifyEmailPage;
    expect(verify.cooldown()).toBe(0);
    verify.resend();
    http
      .expectOne('/api/auth/resend-verification')
      .flush(null, { status: 202, statusText: 'Accepted' });
    expect(verify.info()).toContain('a new code is on its way');
    expect(verify.cooldown()).toBe(60);
  });

  it('keeps the user on verification when the email could not be sent', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl('/signup', AuthPage);
    page.form.patchValue({
      firstName: 'Alex',
      lastName: 'Smith',
      email: 'alex@example.com',
      mobileNumber: '9876543210',
      password: 'a-private-passphrase',
      confirmPassword: 'a-private-passphrase',
    });
    page.submit();
    http
      .expectOne('/api/auth/signup')
      .flush({ title: 'Email failed' }, { status: 503, statusText: 'Service Unavailable' });
    await harness.fixture.whenStable();
    const verify = harness.routeDebugElement!.componentInstance as VerifyEmailPage;
    expect(verify.error()).toContain("couldn't send the verification email");
    expect(verify.cooldown()).toBe(0);
  });

  it('redirects successful login to home and requests protected data', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl('/login', AuthPage);
    page.form.patchValue({ userId: 'alex', password: 'a-private-passphrase' });
    page.submit();
    http.expectOne('/api/auth/login').flush({
      accessToken: 'jwt',
      accessTokenExpiresAt: new Date(Date.now() + 300000).toISOString(),
      refreshToken: 'refresh',
      refreshTokenExpiresAt: new Date(Date.now() + 86400000).toISOString(),
      tokenType: 'Bearer',
    });
    http.expectOne('/api/auth/me').flush({ id: '1', userId: 'alex' });
    await harness.fixture.whenStable();
    const data = http.expectOne('/core/WeatherForecast');
    expect(data.request.headers.get('Authorization')).toBe('Bearer jwt');
    data.flush([{ date: '2026-12-02', temperatureC: 20, temperatureF: 67, summary: 'Mild' }]);
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/home');
    expect(harness.routeNativeElement?.textContent).toContain('Hello, alex');
    expect(harness.routeNativeElement?.textContent).toContain('Mild');
  });

  function sessionConflict(harness: RouterTestingHarness, page: AuthPage): HTMLDialogElement {
    const dialog = harness.routeNativeElement!.querySelector('dialog')!;
    dialog.showModal = vi.fn(() => {
      dialog.open = true;
    });
    dialog.close = vi.fn(() => {
      dialog.open = false;
    });
    page.form.patchValue({ userId: 'alex', password: 'a-private-passphrase' });
    page.submit();
    http
      .expectOne('/api/auth/login')
      .flush(
        { code: 'alreadyLoggedIn', title: 'You are already logged in on another device.' },
        { status: 409, statusText: 'Conflict' },
      );
    harness.detectChanges();
    expect(dialog.open).toBe(true);
    expect(page.error()).toBe('');
    return dialog;
  }

  it.each(['button', 'escape'])(
    'cancels the session popup using %s without sending another request',
    async (action) => {
      const harness = await RouterTestingHarness.create();
      const page = await harness.navigateByUrl('/login', AuthPage);
      const dialog = sessionConflict(harness, page);
      if (action === 'button') {
        dialog.querySelector<HTMLButtonElement>('.button-outline')!.click();
      } else {
        const event = new Event('cancel', { cancelable: true });
        dialog.dispatchEvent(event);
        expect(event.defaultPrevented).toBe(true);
      }
      harness.detectChanges();
      expect(dialog.open).toBe(false);
      expect(page.sessionConflict()).toBe(false);
      expect(TestBed.inject(Router).url).toBe('/login');
      page.stayLogin();
      http.expectNone('/api/auth/login');
      http.expectNone('/api/auth/logout');
    },
  );

  it('confirms session replacement once with the original credentials and signs in here', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl('/login', AuthPage);
    const dialog = sessionConflict(harness, page);
    page.form.patchValue({ userId: 'changed', password: 'changed-password' });
    dialog.querySelector<HTMLButtonElement>('.button-primary')!.click();
    page.stayLogin();
    page.submit();
    page.cancelSessionLogin();
    expect(dialog.open).toBe(true);
    const replacement = http.expectOne('/api/auth/login');
    expect(replacement.request.body).toEqual({
      userId: 'alex',
      password: 'a-private-passphrase',
      replaceExistingSessions: true,
    });
    replacement.flush({
      accessToken: 'replacement-jwt',
      accessTokenExpiresAt: new Date(Date.now() + 300000).toISOString(),
      refreshToken: 'replacement-refresh',
      refreshTokenExpiresAt: new Date(Date.now() + 86400000).toISOString(),
      tokenType: 'Bearer',
    });
    http.expectOne('/api/auth/me').flush({ id: '1', userId: 'alex', roles: ['User'] });
    await harness.fixture.whenStable();
    http.expectOne('/core/WeatherForecast').flush([]);
    expect(dialog.isConnected).toBe(false);
    expect(harness.routeNativeElement?.querySelector('dialog[open]')).toBeNull();
    expect(TestBed.inject(Router).url).toBe('/home');
  });

  it('shows replacement failures and does not claim successful login', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl('/login', AuthPage);
    const dialog = sessionConflict(harness, page);
    page.stayLogin();
    http
      .expectOne('/api/auth/login')
      .flush(
        { title: 'Too many requests. Try again later.' },
        { status: 429, statusText: 'Too Many Requests' },
      );
    harness.detectChanges();
    expect(dialog.open).toBe(false);
    expect(page.busy()).toBe(false);
    expect(page.error()).toBe('Too many attempts. Please wait a minute and try again.');
    expect(TestBed.inject(Router).url).toBe('/login');
    page.stayLogin();
    http.expectNone('/api/auth/login');
    http.expectNone('/api/auth/me');
  });

  it('does not open the popup for unrelated conflicts', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl('/login', AuthPage);
    page.form.patchValue({ userId: 'alex', password: 'a-private-passphrase' });
    page.submit();
    http
      .expectOne('/api/auth/login')
      .flush({ title: 'An unrelated conflict.' }, { status: 409, statusText: 'Conflict' });
    expect(page.sessionConflict()).toBe(false);
    expect(page.error()).toBe('An unrelated conflict.');
  });

  it('shows API login errors and allows retry', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl('/login', AuthPage);
    page.form.patchValue({ userId: 'alex', password: 'wrong' });
    page.submit();
    http
      .expectOne('/api/auth/login')
      .flush(
        { title: 'Invalid email, user ID or password.' },
        { status: 401, statusText: 'Unauthorized' },
      );
    harness.detectChanges();
    expect(page.busy()).toBe(false);
    expect(harness.routeNativeElement?.querySelector('[role="alert"]')?.textContent).toContain(
      'Invalid email, user ID or password.',
    );
    expect(TestBed.inject(Router).url).toBe('/login');
  });
});
