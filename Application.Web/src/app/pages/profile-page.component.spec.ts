import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../app.routes';
import { authInterceptor } from '../auth/auth.interceptor';
import { AuthService } from '../auth/auth.service';
import { AuthPage } from './auth-page.component';
import { ProfilePage } from './profile-page.component';

const currentPassword = 'current-private-passphrase';
const newPassword = 'new-private-passphrase';

describe('Profile password change', () => {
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

  async function profile(
    harness: RouterTestingHarness,
    role: 'User' | 'Admin' = 'User',
    section = '',
  ): Promise<ProfilePage> {
    const login = await harness.navigateByUrl('/login', AuthPage);
    login.form.patchValue({ userId: 'member', password: currentPassword });
    login.submit();
    http.expectOne('/api/auth/login').flush({
      accessToken: 'profile-jwt',
      accessTokenExpiresAt: new Date(Date.now() + 300000).toISOString(),
      refreshToken: 'profile-refresh',
      refreshTokenExpiresAt: new Date(Date.now() + 86400000).toISOString(),
      tokenType: 'Bearer',
    });
    http.expectOne('/api/auth/me').flush({
      id: 'member',
      userId: 'member',
      firstName: 'Member',
      middleName: null,
      lastName: 'Example',
      email: 'member@example.com',
      mobileNumber: '+919876543210',
      roles: [role],
      revision: 4,
    });
    await harness.fixture.whenStable();
    if (role === 'User') http.expectOne('/core/WeatherForecast').flush([]);
    else {
      http.expectOne('/api/admin/summary').flush({});
      http
        .expectOne('/api/admin/users?page=1&pageSize=20')
        .flush({ items: [], page: 1, pageSize: 20, totalCount: 0 });
      http
        .expectOne('/api/admin/activity?page=1&pageSize=20')
        .flush({ items: [], page: 1, pageSize: 20, totalCount: 0 });
    }
    return harness.navigateByUrl(`/profile${section}`, ProfilePage);
  }

  it('requires sign-in without issuing password requests', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/profile', AuthPage);
    expect(TestBed.inject(Router).url).toBe('/login');
    http.expectNone('/api/auth/change-password');
  });

  it('requires current/new/confirmation and preserves session on a rejected current password', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await profile(harness);
    page.form.patchValue({ currentPassword, newPassword, confirmPassword: 'mismatch' });
    page.submit();
    http.expectNone('/api/auth/change-password');
    page.form.controls.confirmPassword.setValue(newPassword);
    page.submit();
    const request = http.expectOne('/api/auth/change-password');
    expect(request.request.headers.get('Authorization')).toBe('Bearer profile-jwt');
    expect(request.request.body).toEqual({
      currentPassword,
      newPassword,
      confirmPassword: newPassword,
    });
    request.flush(
      { title: 'Current password is incorrect.' },
      { status: 400, statusText: 'Bad Request' },
    );
    expect(page.error()).toBe('Current password is incorrect.');
    expect(TestBed.inject(AuthService).tokens()).not.toBeNull();
    expect(page.result()).toBeNull();
  });

  it('updates only the signed-in admin using current revision and reports server conflict', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await profile(harness, 'Admin', '?section=manage');
    expect(page.section).toBe('manage');
    page.profileForm.patchValue({
      firstName: 'Updated',
      middleName: 'Jay',
      lastName: 'Admin',
      email: 'new@example.com',
      mobileNumber: '+919876543210',
    });
    page.saveProfile();
    const request = http.expectOne('/api/admin/users/member');
    expect(request.request.method).toBe('PUT');
    expect(request.request.body).toEqual({
      firstName: 'Updated',
      middleName: 'Jay',
      lastName: 'Admin',
      email: 'new@example.com',
      mobileNumber: '+919876543210',
      role: 'Admin',
      isActive: true,
      revision: 4,
    });
    request.flush(
      { title: 'The last active administrator cannot be made verification-pending.' },
      { status: 409, statusText: 'Conflict' },
    );
    expect(page.error()).toContain('last active administrator');
    expect(TestBed.inject(AuthService).tokens()).not.toBeNull();
    page.saveProfile();
    http.expectOne('/api/admin/users/member').flush({ message: 'User saved.' });
    await harness.fixture.whenStable();
    expect(TestBed.inject(AuthService).tokens()).toBeNull();
    expect(TestBed.inject(Router).url).toBe('/login?changed=1');
  });

  it('does not expose administrator profile editing to a general user', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await profile(harness, 'User', '?section=manage');
    expect(page.section).toBe('password');
    page.saveProfile();
    http.expectNone((request) => request.url.startsWith('/api/admin/'));
  });

  for (const notificationSent of [true, false]) {
    it(`clears revoked session and shows the committed outcome when notificationSent=${notificationSent}`, async () => {
      const harness = await RouterTestingHarness.create();
      const page = await profile(harness);
      page.form.patchValue({ currentPassword, newPassword, confirmPassword: newPassword });
      page.submit();
      const message = notificationSent
        ? 'Password changed and email notification sent.'
        : 'Password changed, but notification failed. Sign in with your new password.';
      http
        .expectOne('/api/auth/change-password')
        .flush({ passwordChanged: true, notificationSent, message });
      harness.detectChanges();
      expect(page.result()?.notificationSent).toBe(notificationSent);
      expect(TestBed.inject(AuthService).tokens()).toBeNull();
      expect(page.form.controls.currentPassword.value).toBe('');
      expect(page.form.controls.newPassword.value).toBe('');
      expect(harness.routeNativeElement?.textContent).toContain(message);
      expect(harness.routeNativeElement?.textContent).toContain('Sign in with new password');
      expect(harness.routeNativeElement?.textContent).not.toContain(newPassword);
      expect(TestBed.inject(Router).url).toBe('/profile');
      http.expectNone('/api/auth/logout');
    });
  }
});
