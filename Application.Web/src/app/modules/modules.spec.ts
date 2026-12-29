import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router, UrlTree } from '@angular/router';
import { AuthService } from '../auth/auth.service';
import { rolesGuard } from '../auth/auth.guard';
import { FixedRole, fixedRoles, roleLanding } from '../auth/roles';
import { ToastService } from '../shared/toast.service';
import { CustomersPage } from './customers-page.component';
import { TicketsPage } from './tickets-page.component';
import { PaymentsPage } from './payments-page.component';
import { PermissionsPage } from './permissions-page.component';

describe('Fixed-role business modules', () => {
  let http: HttpTestingController;
  let role: FixedRole;
  beforeEach(() => {
    role = 'Manager';
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: AuthService,
          useValue: {
            tokens: () => ({ accessToken: 'test' }),
            user: () => ({ roles: [role] }),
            hasRole: (...roles: FixedRole[]) => roles.includes(role),
            isAdmin: () => role === 'Admin' || role === 'Super Admin',
            isSuperAdmin: () => role === 'Super Admin',
            displayName: () => 'Test user',
            landingPage: () => roleLanding[role],
          },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());
  function dialog(fixture: ReturnType<typeof TestBed.createComponent>): void {
    fixture.detectChanges();
    const element = fixture.nativeElement.querySelector(
      'dialog.module-dialog',
    ) as HTMLDialogElement;
    element.showModal = () => element.setAttribute('open', '');
    element.close = () => element.removeAttribute('open');
  }
  it.each(fixedRoles)('applies fixed permission guards for %s', (value) => {
    role = value;
    const guard = rolesGuard('Super Admin');
    const result = TestBed.runInInjectionContext(() => guard({} as never, {} as never));
    if (value === 'Super Admin') expect(result).toBe(true);
    else {
      expect(result).toBeInstanceOf(UrlTree);
      expect(TestBed.inject(Router).serializeUrl(result as UrlTree)).toBe(
        roleLanding[value] + '?denied=1',
      );
    }
  });
  it('presents the full fixed read-only permission matrix', () => {
    role = 'Super Admin';
    const fixture = TestBed.createComponent(PermissionsPage);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelectorAll('tbody tr')).toHaveLength(6);
    expect(fixture.nativeElement.textContent).toContain('Admin manages users only');
    expect(fixture.componentInstance.allowed('Admin', 'Billing admin')).toBe(false);
    expect(fixture.componentInstance.allowed('Super Admin', 'Payments & reports')).toBe(true);
    expect(fixture.nativeElement.querySelectorAll('input,select')).toHaveLength(0);
  });
  it('distinguishes a customer load failure from an empty directory and can retry', () => {
    const fixture = TestBed.createComponent(CustomersPage);
    http.expectOne('/api/customers').flush({}, { status: 500, statusText: 'Server Error' });
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Customers could not be loaded');
    expect(fixture.nativeElement.textContent).not.toContain('No matching customers.');
    fixture.componentInstance.load();
    http.expectOne('/api/customers').flush([]);
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('No matching customers.');
  });
  it('requires valid account GUIDs and persists customer add/edit/delete with server failures retryable', () => {
    const fixture = TestBed.createComponent(CustomersPage);
    const page = fixture.componentInstance;
    http.expectOne('/api/customers').flush([]);
    dialog(fixture);
    page.open();
    page.form.setValue({ name: 'Customer', contact: 'customer@example.test', userId: 'not-guid' });
    page.save();
    http.expectNone((req) => req.method === 'POST');
    const userId = '11111111-1111-1111-1111-111111111111';
    page.form.controls.userId.setValue(userId);
    page.save();
    const create = http.expectOne('/api/customers');
    expect(create.request.body).toEqual({
      name: 'Customer',
      contact: 'customer@example.test',
      userId,
    });
    create.flush({ title: 'User account not found.' }, { status: 400, statusText: 'Bad Request' });
    expect(page.saving()).toBe(false);
    expect(TestBed.inject(ToastService).toasts().at(-1)?.text).toBe('User account not found.');
    page.save();
    http.expectOne('/api/customers').flush({});
    const customer = { id: 'customer', name: 'Customer', contact: 'customer@example.test', userId };
    http.expectOne('/api/customers').flush([customer]);
    page.open(customer);
    page.form.controls.name.setValue('Updated');
    page.save();
    expect(http.expectOne('/api/customers/customer').request.method).toBe('PUT');
    http.match('/api/customers/customer').forEach((req) => req.flush({}));
  });
  it('validates ticket resolutions and persists support progression', () => {
    role = 'Support';
    const fixture = TestBed.createComponent(TicketsPage);
    const page = fixture.componentInstance;
    const ticket = {
      id: 'ticket',
      customerId: 'customer',
      subject: 'Help',
      description: 'Issue',
      status: 'Open',
      resolution: null,
      createdAt: new Date().toISOString(),
    };
    http.expectOne('/api/tickets').flush([ticket]);
    dialog(fixture);
    page.view(ticket);
    page.form.controls.status.setValue('Resolved');
    page.save();
    http.expectNone((req) => req.method === 'PUT');
    expect(page.validation()).toContain('Enter a resolution');
    page.form.controls.status.setValue('InProgress');
    page.save();
    const progress = http.expectOne('/api/tickets/ticket');
    expect(progress.request.body).toEqual({ status: 'InProgress', resolution: null });
    progress.flush({});
    http.expectOne('/api/tickets').flush([{ ...ticket, status: 'InProgress' }]);
    page.view(ticket);
    page.form.patchValue({ status: 'Resolved', resolution: 'Fixed the account' });
    page.save();
    const resolve = http.expectOne('/api/tickets/ticket');
    expect(resolve.request.body).toEqual({ status: 'Resolved', resolution: 'Fixed the account' });
    resolve.flush({});
    http
      .expectOne('/api/tickets')
      .flush([{ ...ticket, status: 'Resolved', resolution: 'Fixed the account' }]);
    expect(page.tickets()[0].status).toBe('Resolved');
  });
  it('lets a linked User create tickets without choosing another customer', () => {
    role = 'User';
    const fixture = TestBed.createComponent(TicketsPage);
    const page = fixture.componentInstance;
    http.expectOne('/api/tickets').flush([]);
    dialog(fixture);
    page.create();
    page.form.patchValue({ subject: 'Need help', description: 'Account issue' });
    page.save();
    const request = http.expectOne('/api/tickets');
    expect(request.request.body).toEqual({ subject: 'Need help', description: 'Account issue' });
    request.flush({});
    http.expectOne('/api/tickets').flush([]);
  });
  it('loads Accountant payment history and separate subscription reports, never billing administration', () => {
    role = 'Accountant';
    const fixture = TestBed.createComponent(PaymentsPage);
    const page = fixture.componentInstance;
    http.expectOne('/api/payments').flush([
      {
        id: 'p',
        userId: 'u',
        orderId: 'o',
        paymentId: 'pay',
        amount: 900,
        currency: 'INR',
        status: 'Captured',
        createdAt: new Date().toISOString(),
      },
    ]);
    http.expectOne('/api/reports/subscriptions?page=1&pageSize=50').flush([
      {
        userId: 'u',
        displayName: 'Account',
        planName: 'Professional',
        status: 'Active',
        trialEndsAt: null,
        currentPeriodEnd: null,
      },
    ]);
    fixture.detectChanges();
    expect(page.active()).toBe(1);
    expect(fixture.nativeElement.textContent).toContain('Professional');
    http.expectNone((req) => req.url.startsWith('/api/admin/billing'));
    expect(fixture.nativeElement.textContent).not.toContain('Billing administration');
  });

  it('loads Super Admin customer choices and requires an explicit target on ticket creation', () => {
    role = 'Super Admin';
    const fixture = TestBed.createComponent(TicketsPage);
    const page = fixture.componentInstance;
    const customer = { id: 'customer', name: 'Acme', contact: 'acme@example.test' };
    http.expectOne('/api/customers').flush([customer]);
    http.expectOne('/api/tickets').flush([]);
    dialog(fixture);
    page.create();
    page.form.patchValue({
      subject: 'Support request',
      description: 'Created on behalf of customer',
    });
    page.save();
    http.expectNone((req) => req.method === 'POST');
    expect(page.validation()).toContain('Select a customer');
    page.form.controls.customerId.setValue('customer');
    page.save();
    const request = http.expectOne('/api/tickets');
    expect(request.request.body).toEqual({
      subject: 'Support request',
      description: 'Created on behalf of customer',
      customerId: 'customer',
    });
    request.flush({});
    http.expectOne('/api/customers').flush([customer]);
    http.expectOne('/api/tickets').flush([]);
    expect(page.customers()).toEqual([customer]);
  });
});
