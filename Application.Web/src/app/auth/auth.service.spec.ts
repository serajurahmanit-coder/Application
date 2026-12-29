import { TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter, Router } from '@angular/router';
import { AuthService, TokenResponse } from './auth.service';
import { authInterceptor } from './auth.interceptor';

const profile = { id: 'test-id', userId: 'alex' };
const tokens = (expiry = Date.now() + 300_000): TokenResponse => ({
  accessToken: 'signed-access-token',
  accessTokenExpiresAt: new Date(expiry).toISOString(),
  refreshToken: 'opaque-refresh-token',
  refreshTokenExpiresAt: new Date(Date.now() + 86400_000).toISOString(),
  tokenType: 'Bearer',
});

describe('AuthService', () => {
  let auth: AuthService;
  let http: HttpTestingController;
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    auth = TestBed.inject(AuthService);
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  function login(response = tokens()): void {
    auth.login({ userId: 'alex', password: 'a-private-passphrase' }).subscribe();
    const login = http.expectOne('/api/auth/login');
    expect(login.request.headers.has('Authorization')).toBe(false);
    login.flush(response);
    const me = http.expectOne('/api/auth/me');
    expect(me.request.headers.get('Authorization')).toBe(`Bearer ${response.accessToken}`);
    me.flush(profile);
  }

  it('signs in, fetches the real profile and does not persist tokens', () => {
    const local = vi.spyOn(Storage.prototype, 'setItem');
    login();
    expect(auth.user()).toEqual(profile);
    expect(auth.tokens()?.accessToken).toBe('signed-access-token');
    expect(local).not.toHaveBeenCalled();
    local.mockRestore();
  });

  it('does not refresh before access expiry', () => {
    login();
    let token = '';
    auth.accessToken().subscribe((value) => (token = value));
    expect(token).toBe('signed-access-token');
    http.expectNone('/api/auth/refresh');
  });

  it('shares one rotation across concurrent requests after access expiry', () => {
    login();
    vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 301_000);
    const received: string[] = [];
    auth.accessToken().subscribe((value) => received.push(value));
    auth.accessToken().subscribe((value) => received.push(value));
    const refresh = http.expectOne('/api/auth/refresh');
    expect(refresh.request.body).toEqual({ refreshToken: 'opaque-refresh-token' });
    refresh.flush({ ...tokens(), accessToken: 'rotated-token', refreshToken: 'rotated-refresh' });
    expect(received).toEqual(['rotated-token', 'rotated-token']);
    expect(auth.tokens()?.refreshToken).toBe('rotated-refresh');
    vi.restoreAllMocks();
  });

  it('clears the session and redirects when refresh is rejected', () => {
    login();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 301_000);
    let rejected = false;
    auth.accessToken().subscribe({ error: () => (rejected = true) });
    http.expectOne('/api/auth/refresh').flush({}, { status: 401, statusText: 'Unauthorized' });
    expect(rejected).toBe(true);
    expect(auth.tokens()).toBeNull();
    expect(navigate).toHaveBeenCalledWith(['/login'], { queryParams: { expired: '1' } });
    vi.restoreAllMocks();
  });

  it('revokes the refresh session and clears state on logout', () => {
    login();
    auth.logout().subscribe();
    const request = http.expectOne('/api/auth/logout');
    expect(request.request.body).toEqual({ refreshToken: 'opaque-refresh-token' });
    request.flush(null);
    expect(auth.user()).toBeNull();
    expect(auth.tokens()).toBeNull();
  });

  it('does not restore a signed-out session from a late refresh response', () => {
    login();
    vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 301_000);
    let rejected = false;
    auth.accessToken().subscribe({ error: () => (rejected = true) });
    const refresh = http.expectOne('/api/auth/refresh');
    auth.logout().subscribe();
    http.expectOne('/api/auth/logout').flush(null);
    refresh.flush({ ...tokens(), accessToken: 'late-token' });
    expect(rejected).toBe(true);
    expect(auth.tokens()).toBeNull();
    vi.restoreAllMocks();
  });

  it('reports login failure without retaining a session', () => {
    let rejected = false;
    auth.login({ userId: 'alex', password: 'wrong' }).subscribe({ error: () => (rejected = true) });
    http
      .expectOne('/api/auth/login')
      .flush(
        { title: 'Invalid user ID or password.' },
        { status: 401, statusText: 'Unauthorized' },
      );
    expect(rejected).toBe(true);
    expect(auth.tokens()).toBeNull();
    http.expectNone('/api/auth/me');
  });

  it('creates an account and verifies email without signing in or sending a role', () => {
    const request = {
      firstName: 'Alex',
      middleName: null,
      lastName: 'Smith',
      email: 'alex@example.com',
      mobileNumber: '+919876543210',
      password: 'a-private-passphrase',
      confirmPassword: 'a-private-passphrase',
    };
    auth.signup(request).subscribe();
    const signup = http.expectOne('/api/auth/signup');
    expect(signup.request.body).toEqual(request);
    signup.flush(
      { email: request.email, codeExpiresAt: new Date().toISOString() },
      { status: 202, statusText: 'Accepted' },
    );
    auth.verifyEmail(request.email, '123456').subscribe();
    const verify = http.expectOne('/api/auth/verify-email');
    expect(verify.request.body).toEqual({ email: request.email, code: '123456' });
    expect(verify.request.headers.has('Authorization')).toBe(false);
    verify.flush(null, { status: 204, statusText: 'No Content' });
    auth.resendVerification(request.email).subscribe();
    http
      .expectOne('/api/auth/resend-verification')
      .flush(null, { status: 202, statusText: 'Accepted' });
    expect(auth.tokens()).toBeNull();
  });
});
