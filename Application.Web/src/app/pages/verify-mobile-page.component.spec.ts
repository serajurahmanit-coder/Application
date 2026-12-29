import { Location } from '@angular/common';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../app.routes';
import { authInterceptor } from '../auth/auth.interceptor';
import { AuthService } from '../auth/auth.service';
import { AuthPage } from './auth-page.component';
import { VerifyMobilePage } from './verify-mobile-page.component';

const challenge = {
  email: 'alex@example.com',
  mobileNumber: '+919876543210',
  verificationMethod: 'mobile-test',
  developmentCode: '048291',
  codeExpiresAt: new Date(Date.now() + 600000).toISOString(),
};

describe('Development mobile OTP', () => {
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

  it('shows a test OTP after signup and clears it after verification without confirming email', async () => {
    const harness = await RouterTestingHarness.create();
    const signup = await harness.navigateByUrl('/signup', AuthPage);
    signup.form.patchValue({
      firstName: 'Alex',
      lastName: 'Smith',
      email: challenge.email,
      mobileNumber: challenge.mobileNumber,
      password: 'a-private-passphrase',
      confirmPassword: 'a-private-passphrase',
    });
    signup.submit();
    http.expectOne('/api/auth/signup').flush(challenge, { status: 202, statusText: 'Accepted' });
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/verify-mobile');
    harness.detectChanges();
    expect(harness.routeNativeElement?.textContent).toContain('No SMS is sent.');
    expect(
      harness.routeNativeElement?.querySelector('[data-testid="development-otp"]')?.textContent,
    ).toBe('048291');
    expect(JSON.stringify(TestBed.inject(Location).getState())).not.toContain('048291');
    const page = harness.routeDebugElement!.componentInstance as VerifyMobilePage;
    expect(page.cooldown()).toBeGreaterThan(0);
    page.resend();
    http.expectNone('/api/auth/resend-mobile');
    page.form.controls.code.setValue('12345');
    page.verify();
    http.expectNone('/api/auth/verify-mobile');
    page.form.controls.code.setValue('000000');
    page.verify();
    const wrong = http.expectOne('/api/auth/verify-mobile');
    expect(wrong.request.headers.has('Authorization')).toBe(false);
    wrong.flush(
      { title: 'The mobile test code is invalid or has expired.' },
      { status: 400, statusText: 'Bad Request' },
    );
    expect(page.error()).toContain('invalid or has expired');
    page.form.controls.code.setValue('048291');
    page.verify();
    const verify = http.expectOne('/api/auth/verify-mobile');
    expect(verify.request.body).toEqual({ email: challenge.email, code: '048291' });
    verify.flush(null, { status: 204, statusText: 'No Content' });
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/login?verified=mobile-test');
    expect(TestBed.inject(AuthService).mobileChallenge()).toBeNull();
    expect(harness.routeNativeElement?.textContent).toContain(
      'Mobile test verification complete (no SMS sent).',
    );
    expect(harness.routeNativeElement?.textContent).not.toContain('Email verified.');
  });

  it('resumes pending mobile login and generates a new test challenge', async () => {
    const harness = await RouterTestingHarness.create();
    const login = await harness.navigateByUrl('/login', AuthPage);
    login.form.patchValue({ userId: challenge.email, password: 'a-private-passphrase' });
    login.submit();
    http
      .expectOne('/api/auth/login')
      .flush(
        { title: 'Complete mobile test verification.', verificationMethod: 'mobile-test' },
        { status: 403, statusText: 'Forbidden' },
      );
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/verify-mobile');
    const page = harness.routeDebugElement!.componentInstance as VerifyMobilePage;
    expect(page.form.controls.email.value).toBe(challenge.email);
    page.resend();
    const resend = http.expectOne('/api/auth/resend-mobile');
    expect(resend.request.body).toEqual({ email: challenge.email });
    resend.flush(challenge, { status: 202, statusText: 'Accepted' });
    expect(page.cooldown()).toBe(60);
    expect(page.shownChallenge()?.developmentCode).toBe('048291');
    page.form.controls.email.setValue('another@example.com');
    expect(page.shownChallenge()).toBeNull();
  });

  it('supports direct/reloaded navigation, validates email and displays resend failures', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl('/verify-mobile', VerifyMobilePage);
    expect(page.shownChallenge()).toBeNull();
    page.resend();
    http.expectNone('/api/auth/resend-mobile');
    page.form.controls.email.setValue(challenge.email);
    page.resend();
    http.expectOne('/api/auth/resend-mobile').flush(null, { status: 404, statusText: 'Not Found' });
    expect(page.busy()).toBe(false);
    expect(page.error()).not.toBe('');
    page.resend();
    http.expectOne('/api/auth/resend-mobile').flush(null, { status: 202, statusText: 'Accepted' });
    expect(page.info()).toContain('No new code issued');
    expect(page.shownChallenge()).toBeNull();
  });
});
