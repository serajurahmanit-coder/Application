import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../app.routes';
import { authInterceptor } from '../auth/auth.interceptor';
import { AuthService } from '../auth/auth.service';
import { ToastService } from '../shared/toast.service';
import { AuthPage } from './auth-page.component';
import { AdminPage } from './admin-page.component';
import { HomePage } from './home-page.component';

const summary = {
  totalAccounts: 25,
  adminAccounts: 2,
  generalAccounts: 23,
  pendingVerification: 3,
  activityLast24Hours: 9,
};
const admin = { id: 'admin-id', userId: 'workspace-admin', roles: ['Admin'] };
const activity = {
  items: [
    {
      id: 21,
      actorId: admin.id,
      actor: admin.userId,
      action: 'LoginSucceeded',
      method: null,
      endpoint: null,
      statusCode: 200,
      occurredAt: '2026-12-02T12:00:00Z',
    },
  ],
  page: 1,
  pageSize: 20,
  totalCount: 21,
};
const users = {
  items: [
    {
      id: 'general-id',
      userId: 'alex@example.com',
      firstName: 'Alex',
      middleName: null,
      lastName: 'Smith',
      email: 'alex@example.com',
      mobileNumber: '+919876543210',
      roles: ['User'],
      isActive: true,
      emailVerified: false,
      mobileVerified: false,
      isDevelopmentMobileAccount: true,
      verificationPending: true,
      lockoutEnd: null,
      isManagedAccount: false,
      revision: 3,
    },
  ],
  page: 1,
  pageSize: 20,
  totalCount: 1,
};

describe('Role-based dashboards', () => {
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

  function toasts() {
    return TestBed.inject(ToastService).toasts();
  }

  function flushAdmin(page = 1): void {
    const requests = [
      http.expectOne('/api/admin/summary'),
      http.expectOne('/api/admin/users?page=1&pageSize=20'),
      http.expectOne(`/api/admin/activity?page=${page}&pageSize=20`),
    ];
    for (const request of requests)
      expect(request.request.headers.get('Authorization')).toBe('Bearer admin-jwt');
    requests[0].flush(summary);
    requests[1].flush(users);
    requests[2].flush({
      ...activity,
      page,
      items:
        page === 1
          ? activity.items
          : [{ ...activity.items[0], id: 1, action: 'Logout', statusCode: 204 }],
    });
  }

  async function signIn(harness: RouterTestingHarness, roles: string[]): Promise<void> {
    const login = await harness.navigateByUrl('/login', AuthPage);
    login.form.patchValue({ userId: admin.userId, password: 'a-private-passphrase' });
    login.submit();
    http.expectOne('/api/auth/login').flush({
      accessToken: 'admin-jwt',
      accessTokenExpiresAt: new Date(Date.now() + 300000).toISOString(),
      refreshToken: 'refresh-token',
      refreshTokenExpiresAt: new Date(Date.now() + 86400000).toISOString(),
      tokenType: 'Bearer',
    });
    http.expectOne('/api/auth/me').flush({ ...admin, roles });
    await harness.fixture.whenStable();
  }

  it('sends anonymous admin visitors to login without requesting admin data', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/admin', AuthPage);
    expect(TestBed.inject(Router).url).toBe('/login');
    http.expectNone((request) => request.url.startsWith('/api/admin/'));
  });

  it('routes Admin (including multi-role accounts) to admin dashboard with authorized data and pagination', async () => {
    const harness = await RouterTestingHarness.create();
    await signIn(harness, ['Admin', 'User']);
    expect(TestBed.inject(Router).url).toBe('/admin');
    expect(TestBed.inject(AuthService).isAdmin()).toBe(true);
    http.expectNone('/core/WeatherForecast');
    flushAdmin();
    harness.detectChanges();
    const page = harness.routeDebugElement!.componentInstance as AdminPage;
    expect(page.actionLabel('SessionsReplaced')).toBe('Previous sessions signed out');
    expect(harness.routeNativeElement?.textContent).toContain('Workspace overview');
    expect(harness.routeNativeElement?.textContent).toContain('Signed in');
    page.changePage(1);
    flushAdmin(2);
    harness.detectChanges();
    expect(harness.routeNativeElement?.textContent).toContain('Signed out');
    expect(harness.routeNativeElement?.textContent).toContain('Page 2');
    page.changePage(1);
    http.expectNone((request) => request.url.startsWith('/api/admin/'));
    page.tab.set('users');
    harness.detectChanges();
    expect(harness.routeNativeElement?.textContent).toContain('alex@example.com');
    expect(harness.routeNativeElement?.textContent).toContain('Verification pending');
    expect(harness.routeNativeElement?.textContent).toContain('Mobile test pending');
    await harness.navigateByUrl('/home', AdminPage);
    expect(TestBed.inject(Router).url).toBe('/admin');
    http.expectNone('/core/WeatherForecast');
  });

  it('keeps general users on their own dashboard and denies direct admin navigation', async () => {
    const harness = await RouterTestingHarness.create();
    await signIn(harness, ['User']);
    expect(TestBed.inject(Router).url).toBe('/home');
    http.expectOne('/core/WeatherForecast').flush([]);
    await harness.navigateByUrl('/admin', HomePage);
    expect(TestBed.inject(Router).url).toBe('/home?denied=1');
    harness.detectChanges();
    expect(harness.routeNativeElement?.textContent).toContain('Admin access is restricted.');
    http.expectNone((request) => request.url.startsWith('/api/admin/'));
    expect(TestBed.inject(AuthService).isAdmin()).toBe(false);
  });

  it('shows server authorization failures explicitly and supports retry and failed logout', async () => {
    const harness = await RouterTestingHarness.create();
    await signIn(harness, ['Admin']);
    const usersRequest = http.expectOne('/api/admin/users?page=1&pageSize=20');
    const activityRequest = http.expectOne('/api/admin/activity?page=1&pageSize=20');
    http
      .expectOne('/api/admin/summary')
      .flush({ title: 'Forbidden' }, { status: 403, statusText: 'Forbidden' });
    expect(usersRequest.cancelled).toBe(true);
    expect(activityRequest.cancelled).toBe(true);
    const page = harness.routeDebugElement!.componentInstance as AdminPage;
    expect(page.error()).toBe('Forbidden');
    expect(page.loading()).toBe(false);
    page.load();
    flushAdmin();
    expect(page.error()).toBe('');
    page.logout();
    http.expectOne('/api/auth/logout').flush(null, { status: 500, statusText: 'Server Error' });
    expect(page.logoutError()).not.toBe('');
    expect(TestBed.inject(AuthService).tokens()).not.toBeNull();
    page.logout();
    http.expectOne('/api/auth/logout').flush(null, { status: 204, statusText: 'No Content' });
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/login');
    expect(TestBed.inject(AuthService).isAdmin()).toBe(false);
  });

  it('creates users through authorized management API and clears temporary passwords after save', async () => {
    const harness = await RouterTestingHarness.create();
    await signIn(harness, ['Admin']);
    flushAdmin();
    const page = harness.routeDebugElement!.componentInstance as AdminPage;
    page.openEditor('create');
    expect(page.userForm.controls.role.value).toBe('User');
    page.userForm.patchValue({
      firstName: ' New ',
      middleName: ' ',
      lastName: 'Admin',
      email: 'new-admin@example.com',
      mobileNumber: '+919876543210',
      role: 'Admin',
    });
    page.passwordForm.patchValue({
      temporaryPassword: 'a-private-passphrase',
      confirmPassword: 'mismatch',
    });
    page.saveUser();
    http.expectNone((request) => request.method === 'POST');
    page.passwordForm.controls.confirmPassword.setValue('a-private-passphrase');
    page.userForm.controls.firstName.setValue('New123');
    page.saveUser();
    http.expectNone('/api/admin/users');
    page.userForm.controls.firstName.setValue(' New ');
    page.saveUser();
    const create = http.expectOne('/api/admin/users');
    expect(create.request.method).toBe('POST');
    expect(create.request.headers.get('Authorization')).toBe('Bearer admin-jwt');
    expect(create.request.body).toEqual({
      user: {
        firstName: 'New',
        middleName: null,
        lastName: 'Admin',
        email: 'new-admin@example.com',
        mobileNumber: '+919876543210',
        role: 'Admin',
        isActive: true,
        revision: 0,
      },
      temporaryPassword: 'a-private-passphrase',
    });
    create.flush({ message: 'User saved.' });
    flushAdmin();
    expect(page.editorMode()).toBeNull();
    expect(page.passwordForm.controls.temporaryPassword.value).toBe('');
    expect(toasts().map((t) => t.text)).toContain('User saved.');
  });

  it('views a user without mutation and deactivates only after confirmation, surfacing conflicts', async () => {
    const harness = await RouterTestingHarness.create();
    await signIn(harness, ['Admin']);
    flushAdmin();
    const page = harness.routeDebugElement!.componentInstance as AdminPage;
    page.openEditor('view', users.items[0]);
    harness.detectChanges();
    const dialog = harness.routeNativeElement!.querySelector(
      '.create-user-dialog',
    ) as HTMLDialogElement;
    dialog.showModal = () => dialog.setAttribute('open', '');
    dialog.close = () => dialog.removeAttribute('open');
    expect(harness.routeNativeElement?.textContent).toContain('View user');
    page.saveUser();
    http.expectNone((request) => request.method !== 'GET');
    page.openEditor('deactivate', users.items[0]);
    page.closeEditor();
    http.expectNone((request) => request.method !== 'GET');
    page.openEditor('deactivate', users.items[0]);
    page.deactivateUser();
    const conflict = http.expectOne('/api/admin/users/general-id/deactivate');
    expect(conflict.request.method).toBe('POST');
    expect(conflict.request.body).toEqual({ revision: 3 });
    conflict.flush(
      { title: 'This account was changed. Refresh the directory before retrying.' },
      { status: 409, statusText: 'Conflict' },
    );
    expect(
      toasts().some((t) => t.kind === 'error' && t.text.includes('Refresh the directory')),
    ).toBe(true);
    expect(page.editorMode()).toBe('deactivate');
    page.deactivateUser();
    http
      .expectOne('/api/admin/users/general-id/deactivate')
      .flush({ message: 'User deactivated, not permanently deleted.' });
    flushAdmin();
    expect(toasts().some((t) => t.text.includes('not permanently deleted'))).toBe(true);
  });

  it('submits status/role edits with revision and surfaces stale/last-admin conflicts without claiming success', async () => {
    const harness = await RouterTestingHarness.create();
    await signIn(harness, ['Admin']);
    flushAdmin();
    const page = harness.routeDebugElement!.componentInstance as AdminPage;
    page.openEditor('edit', users.items[0]);
    page.userForm.patchValue({ isActive: false, role: 'Admin' });
    page.saveUser();
    const update = http.expectOne('/api/admin/users/general-id');
    expect(update.request.method).toBe('PUT');
    expect(update.request.body.revision).toBe(3);
    expect(update.request.body.isActive).toBe(false);
    update.flush(
      { title: 'The last active administrator cannot be deactivated.' },
      { status: 409, statusText: 'Conflict' },
    );
    expect(toasts().some((t) => t.text.includes('last active administrator'))).toBe(true);
    expect(toasts().some((t) => t.kind === 'success')).toBe(false);
    expect(page.editorMode()).toBe('edit');
    page.openEditor('password', users.items[0]);
    page.passwordForm.patchValue({
      temporaryPassword: 'a-new-private-passphrase',
      confirmPassword: 'a-new-private-passphrase',
    });
    page.saveUser();
    const reset = http.expectOne('/api/admin/users/general-id/password');
    expect(reset.request.body).toEqual({
      temporaryPassword: 'a-new-private-passphrase',
      revision: 3,
    });
    reset.flush({ message: 'Temporary password set.' });
    flushAdmin();
    expect(page.passwordForm.controls.temporaryPassword.value).toBe('');
  });

  it('filters every character across cached pages and sorts and pages without any HTTP calls', async () => {
    const harness = await RouterTestingHarness.create();
    await signIn(harness, ['Admin']);
    const firstPage = Array.from({ length: 20 }, (_, index) => ({
      ...users.items[0],
      id: `alex-${index}`,
    }));
    const zara = {
      ...users.items[0],
      id: 'zara',
      userId: 'zara-id',
      firstName: 'Zara',
      email: 'zara@example.com',
    };
    http.expectOne('/api/admin/summary').flush(summary);
    http.expectOne('/api/admin/activity?page=1&pageSize=20').flush(activity);
    http
      .expectOne('/api/admin/users?page=1&pageSize=20')
      .flush({ ...users, items: firstPage, totalCount: 21 });
    const page = harness.routeDebugElement!.componentInstance as AdminPage;
    page.searchControl.setValue('zara');
    http
      .expectOne('/api/admin/users?page=2&pageSize=20')
      .flush({ ...users, items: [zara], page: 2, totalCount: 21 });
    page.tab.set('users');
    expect(page.users()?.items.map((user) => user.id)).toEqual(['zara']);
    page.searchUsers(true);
    page.changePage(1);
    expect(page.users()?.page).toBe(2);
    expect(page.users()?.items.map((user) => user.id)).toEqual(['zara']);
    for (const term of ['z', 'za', 'zar', 'zara@example.com', 'Zara Smith', 'zara-id']) {
      page.searchControl.setValue(term);
      expect(page.users()?.totalCount).toBe(1);
      expect(page.users()?.page).toBe(1);
      expect(page.users()?.items[0].id).toBe('zara');
      http.expectNone((request) => request.url.startsWith('/api/'));
    }
    for (const term of [
      '+919876543210',
      'User',
      'General user',
      'Verification pending',
      'Mobile test pending',
    ]) {
      page.searchControl.setValue(term);
      expect(page.users()?.totalCount).toBe(21);
    }
    page.searchControl.setValue('missing');
    expect(page.users()?.totalCount).toBe(0);
    page.searchUsers(true);
    page.sortUsers('name');
    expect(page.users()?.items[0].id).toBe('zara');
    page.sortUsers('contact');
    expect(page.users()?.items[0].email).toBe('alex@example.com');
    page.sortUsers('contact');
    expect(page.users()?.items[0].id).toBe('zara');
    page.searchControl.setValue('zara');
    page.load();
    http.expectOne('/api/admin/summary').flush(summary);
    http.expectOne('/api/admin/activity?page=1&pageSize=20').flush(activity);
    const refreshed = http.expectOne('/api/admin/users?page=1&pageSize=20');
    expect(refreshed.request.params.has('search')).toBe(false);
    refreshed.flush({ ...users, items: [{ ...zara, lastName: 'Jones' }] });
    expect(page.users()?.items[0].lastName).toBe('Jones');
    expect(page.search()).toBe('zara');
    page.searchControl.setValue('a'.repeat(201));
    expect(page.searchControl.invalid).toBe(true);
    http.expectNone((request) => request.url.startsWith('/api/'));
  });

  it('loads selected-user activity, preserves its filter on paging and refresh, and clears it for all activity', async () => {
    const harness = await RouterTestingHarness.create();
    await signIn(harness, ['Admin']);
    flushAdmin();
    const page = harness.routeDebugElement!.componentInstance as AdminPage;
    function flushUserActivity(number: number): void {
      http.expectOne('/api/admin/summary').flush(summary);
      http.expectOne('/api/admin/users?page=1&pageSize=20').flush(users);
      http
        .expectOne(`/api/admin/activity?page=${number}&pageSize=20&userId=general-id`)
        .flush({ ...activity, page: number });
    }
    page.showUserActivity(users.items[0]);
    expect(page.tab()).toBe('activity');
    expect(page.activity()).toBeNull();
    flushUserActivity(1);
    harness.detectChanges();
    expect(harness.routeNativeElement?.textContent).toContain('User activity: Alex Smith');
    page.changePage(1);
    flushUserActivity(2);
    page.load();
    flushUserActivity(2);
    page.showRecords('users');
    expect(page.tab()).toBe('users');
    page.showRecords('activity');
    flushAdmin();
    expect(page.activityUser()).toBeNull();
    expect(page.activity()?.page).toBe(1);
    page.showUserActivity(users.items[0]);
    http.expectOne('/api/admin/summary').flush(summary);
    http.expectOne('/api/admin/users?page=1&pageSize=20').flush(users);
    http
      .expectOne('/api/admin/activity?page=1&pageSize=20&userId=general-id')
      .flush({ title: 'Forbidden' }, { status: 403, statusText: 'Forbidden' });
    expect(page.activity()).toBeNull();
    expect(page.error()).toBe('Forbidden');
    expect(page.loading()).toBe(false);
    expect(page.activityUser()?.id).toBe('general-id');
  });

  it('keeps the previous complete cache and reports a failed later directory page', async () => {
    const harness = await RouterTestingHarness.create();
    await signIn(harness, ['Admin']);
    flushAdmin();
    const page = harness.routeDebugElement!.componentInstance as AdminPage;
    page.load();
    http.expectOne('/api/admin/summary').flush(summary);
    http.expectOne('/api/admin/activity?page=1&pageSize=20').flush(activity);
    http.expectOne('/api/admin/users?page=1&pageSize=20').flush({ ...users, totalCount: 21 });
    http
      .expectOne('/api/admin/users?page=2&pageSize=20')
      .flush({ title: 'Directory unavailable' }, { status: 503, statusText: 'Unavailable' });
    expect(page.error()).not.toBe('');
    expect(page.loading()).toBe(false);
    expect(page.users()?.totalCount).toBe(1);
    page.searchControl.setValue('Alex');
    expect(page.users()?.items[0].firstName).toBe('Alex');
    http.expectNone((request) => request.url.startsWith('/api/'));
  });
});
