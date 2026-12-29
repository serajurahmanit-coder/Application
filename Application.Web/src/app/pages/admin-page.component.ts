import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Component, DestroyRef, ElementRef, ViewChild, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { AdminNavigation } from './admin-navigation.component';
import { EMPTY, expand, finalize, forkJoin, map, reduce, throwError } from 'rxjs';
import { fixedRoles, FixedRole } from '../auth/roles';
import { AuthService } from '../auth/auth.service';
import { apiError } from '../auth/api-error';
import { ToastService } from '../shared/toast.service';
import { positionActionPopover } from '../shared/position-action-popover';
import { emailValidators, mobileNumberValidator } from '../auth/validators';
import {
  PersonalNames,
  personalNameControls,
  personalNameFields,
  personalNameHelp,
  normalizePersonalNames,
  userDisplayName,
} from '../auth/personal-names';

interface AdminSummary {
  totalAccounts: number;
  adminAccounts: number;
  generalAccounts: number;
  pendingVerification: number;
  activityLast24Hours: number;
}
interface Page<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
}
interface AdminUser extends PersonalNames {
  id: string;
  userId: string;
  email: string | null;
  mobileNumber: string | null;
  isActive: boolean;
  emailVerified: boolean;
  mobileVerified: boolean;
  isDevelopmentMobileAccount: boolean;
  verificationPending: boolean;
  lockoutEnd: string | null;
  roles: string[];
  isManagedAccount: boolean;
  revision: number;
}
type UserSortColumn = 'name' | 'contact' | 'role' | 'status' | 'verification';

interface AdminActivity {
  id: number;
  actorId: string;
  actor: string;
  action: string;
  method: string | null;
  endpoint: string | null;
  statusCode: number;
  occurredAt: string;
  targetUserId?: string | null;
  targetUser?: string | null;
  details?: string | null;
  deviceType?: string | null;
  browser?: string | null;
  operatingSystem?: string | null;
  ipAddress?: string | null;
  applicationHost?: string | null;
  location?: string | null;
  sessionId?: string | null;
  outcome?: string | null;
  reason?: string | null;
  correlationId?: string | null;
}

@Component({
  selector: 'app-admin-page',
  imports: [DatePipe, NgTemplateOutlet, RouterLink, ReactiveFormsModule, AdminNavigation],
  templateUrl: './admin-page.component.html',
  styleUrls: [
    './admin-page.component.css',
    './admin-user-actions.css',
    '../shared/row-action-icons.css',
    './admin-dialog.css',
    './admin-typography.css',
  ],
})
export class AdminPage {
  readonly auth = inject(AuthService);
  readonly roles = fixedRoles.filter((role) => role !== 'Super Admin' || this.auth.isSuperAdmin());
  private readonly toast = inject(ToastService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  readonly summary = signal<AdminSummary | null>(null);
  readonly users = signal<Page<AdminUser> | null>(null);
  readonly activity = signal<Page<AdminActivity> | null>(null);
  readonly activityUser = signal<AdminUser | null>(null);
  readonly tab = signal<'activity' | 'users'>('activity');
  readonly loading = signal(false);
  readonly error = signal('');
  readonly signingOut = signal(false);
  readonly logoutError = signal('');
  readonly updatedAt = signal<Date | null>(null);
  readonly today = new Date();
  readonly profileMenuOpen = signal(false);
  readonly openUserActions = signal<string | null>(null);
  readonly editorMode = signal<'create' | 'edit' | 'password' | 'view' | 'deactivate' | null>(null);
  readonly selectedUser = signal<AdminUser | null>(null);
  readonly saving = signal(false);
  readonly nameFields = personalNameFields;
  readonly nameHelp = personalNameHelp;
  readonly displayName = userDisplayName;
  readonly searchControl = new FormControl('', {
    nonNullable: true,
    validators: [Validators.maxLength(200)],
  });
  readonly search = signal('');
  readonly sortColumn = signal<UserSortColumn>('name');
  readonly sortDirection = signal<'asc' | 'desc'>('asc');
  readonly userColumns: readonly { key: UserSortColumn; label: string }[] = [
    { key: 'name', label: 'Name' },
    { key: 'contact', label: 'Contact' },
    { key: 'role', label: 'Role' },
    { key: 'status', label: 'Status' },
    { key: 'verification', label: 'Verification' },
  ];
  readonly userForm = new FormGroup({
    ...personalNameControls(),
    email: new FormControl('', { nonNullable: true, validators: emailValidators }),
    mobileNumber: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.maxLength(25), mobileNumberValidator],
    }),
    role: new FormControl<FixedRole>('User', {
      nonNullable: true,
      validators: [Validators.required],
    }),
    isActive: new FormControl(true, { nonNullable: true }),
  });
  readonly passwordForm = new FormGroup(
    {
      temporaryPassword: new FormControl('', {
        nonNullable: true,
        validators: [Validators.required, Validators.minLength(12), Validators.maxLength(1024)],
      }),
      confirmPassword: new FormControl('', {
        nonNullable: true,
        validators: [Validators.required],
      }),
    },
    {
      validators: (form) =>
        form.get('temporaryPassword')?.value === form.get('confirmPassword')?.value
          ? null
          : { mismatch: true },
    },
  );
  private userPage = 1;
  private activityPage = 1;
  private readonly pageSize = 20;
  private directory: AdminUser[] = [];

  @ViewChild(AdminNavigation) private navigation!: AdminNavigation;
  @ViewChild('recordsHeading') private recordsHeading!: ElementRef<HTMLElement>;
  private editorDialog?: HTMLDialogElement;

  @ViewChild('editorDialog') set editorDialogElement(
    dialog: ElementRef<HTMLDialogElement> | undefined,
  ) {
    this.editorDialog = dialog?.nativeElement;
    const element = this.editorDialog;
    if (element) {
      queueMicrotask(() => {
        if (this.editorDialog === element && element.isConnected && this.editorMode()) {
          element.showModal();
        }
      });
    }
  }

  closeMenu(): void {
    this.navigation.close();
  }

  showRecords(tab: 'activity' | 'users'): void {
    if (tab === 'activity' && this.activityUser()) {
      if (this.loading()) return;
      this.activityUser.set(null);
      this.activityPage = 1;
      this.activity.set(null);
      this.load();
    }
    this.tab.set(tab);
    this.closeMenu();
    this.recordsHeading.nativeElement.focus();
  }

  showUserActivity(user: AdminUser): void {
    if (this.loading()) return;
    this.activityUser.set(user);
    this.activityPage = 1;
    this.activity.set(null);
    this.tab.set('activity');
    this.load();
    this.recordsHeading.nativeElement.focus();
  }

  private readonly route = inject(ActivatedRoute);
  private initialCreate = false;

  constructor() {
    const params = this.route.snapshot.queryParamMap;
    if (params.get('section') === 'users') this.tab.set('users');
    this.initialCreate = params.get('action') === 'add';
    this.searchControl.valueChanges
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(() => this.searchUsers());
    this.load();
  }

  searchUsers(clear = false): void {
    if (clear) {
      this.searchControl.setValue('');
      return;
    }
    this.searchControl.markAsTouched();
    if (this.searchControl.invalid) return;
    this.search.set(this.searchControl.value.trim());
    this.userPage = 1;
    this.applyUserQuery();
  }

  sortUsers(column: UserSortColumn): void {
    if (this.loading()) return;
    this.sortDirection.set(
      this.sortColumn() === column && this.sortDirection() === 'asc' ? 'desc' : 'asc',
    );
    this.sortColumn.set(column);
    this.userPage = 1;
    this.applyUserQuery();
  }

  private applyUserQuery(): void {
    if (!this.users()) return;
    const normalize = (value: string) => value.normalize('NFC').toLowerCase();
    const term = normalize(this.search());
    const fields = (user: AdminUser) => ({
      name: this.displayName(user),
      contact: user.email || 'No email',
      role: user.roles.join(', ') || 'No role',
      status: this.userStatus(user),
      verification: this.userVerification(user),
    });
    const matched = this.directory.filter((user) => {
      const values = [
        ...Object.values(fields(user)),
        user.userId,
        user.firstName ?? '',
        user.middleName ?? '',
        user.lastName ?? '',
        user.mobileNumber || 'No mobile number',
        user.roles.includes('User') ? 'General user' : '',
      ];
      return !term || values.some((value) => normalize(value).includes(term));
    });
    const collator = new Intl.Collator(undefined, { sensitivity: 'accent' });
    const direction = this.sortDirection() === 'asc' ? 1 : -1;
    matched.sort((left, right) => {
      const key = this.sortColumn();
      const primary = collator.compare(fields(left)[key], fields(right)[key]);
      const secondary =
        key === 'contact'
          ? collator.compare(
              left.mobileNumber || 'No mobile number',
              right.mobileNumber || 'No mobile number',
            )
          : 0;
      return direction * (primary || secondary) || left.id.localeCompare(right.id);
    });
    this.userPage = Math.min(this.userPage, Math.max(1, Math.ceil(matched.length / this.pageSize)));
    this.users.set({
      items: matched.slice((this.userPage - 1) * this.pageSize, this.userPage * this.pageSize),
      page: this.userPage,
      pageSize: this.pageSize,
      totalCount: matched.length,
    });
  }

  load(): void {
    if (this.loading()) return;
    this.loading.set(true);
    this.error.set('');
    const fetchUsers = (page: number) =>
      this.http
        .get<Page<AdminUser>>('/api/admin/users', {
          params: new HttpParams().set('page', page).set('pageSize', this.pageSize),
        })
        .pipe(
          map((result) => {
            if (
              result.page !== page ||
              result.pageSize !== this.pageSize ||
              !Number.isSafeInteger(result.totalCount) ||
              result.totalCount < 0 ||
              result.totalCount > 100000 * this.pageSize
            ) {
              throw new Error('Invalid user directory page. Refresh dashboard to retry.');
            }
            return result;
          }),
        );
    const directory = fetchUsers(1).pipe(
      expand((page) => {
        if (page.page * page.pageSize >= page.totalCount) return EMPTY;
        if (!page.items.length)
          return throwError(
            () => new Error('User directory changed while loading. Refresh dashboard to retry.'),
          );
        return fetchUsers(page.page + 1);
      }),
      reduce((pages: Page<AdminUser>[], page) => [...pages, page], []),
      map((pages) => {
        const items = pages.flatMap((page) => page.items);
        const total = pages[0].totalCount;
        if (
          pages.some((page) => page.totalCount !== total) ||
          items.length !== total ||
          new Set(items.map((user) => user.id)).size !== total
        ) {
          throw new Error('User directory changed while loading. Refresh dashboard to retry.');
        }
        return { ...pages[0], items };
      }),
    );
    const activityUserId = this.activityUser()?.id;
    const activityUrl =
      `/api/admin/activity?page=${this.activityPage}&pageSize=${this.pageSize}` +
      (activityUserId ? `&userId=${encodeURIComponent(activityUserId)}` : '');
    forkJoin({
      summary: this.http.get<AdminSummary>('/api/admin/summary'),
      users: directory,
      activity: this.http.get<Page<AdminActivity>>(activityUrl),
    })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: (result) => {
          this.summary.set(result.summary);
          this.directory = result.users.items;
          this.users.set(result.users);
          this.applyUserQuery();
          this.activity.set(result.activity);
          this.updatedAt.set(new Date());
          if (this.initialCreate) {
            this.initialCreate = false;
            this.openEditor('create');
          }
        },
        error: (error: unknown) => this.error.set(apiError(error)),
      });
  }

  changePage(direction: -1 | 1): void {
    if (this.loading()) return;
    const page = this.tab() === 'users' ? this.users() : this.activity();
    if (!page) return;
    const next = page.page + direction;
    if (next < 1 || (next - 1) * page.pageSize >= page.totalCount) return;
    if (this.tab() === 'users') {
      this.userPage = next;
      this.applyUserQuery();
    } else {
      this.activityPage = next;
      this.load();
    }
  }

  positionUserActions(event: MouseEvent, popover: HTMLElement): void {
    positionActionPopover(event, popover, 160);
  }

  userActionsToggled(id: string, event: Event): void {
    const popover = event.target;
    if (!(popover instanceof HTMLElement)) return;
    if (popover.matches(':popover-open')) this.openUserActions.set(id);
    else if (this.openUserActions() === id) this.openUserActions.set(null);
  }

  userInitials(user: AdminUser): string {
    const parts = this.displayName(user).trim().split(/\s+/u);
    return (
      (Array.from(parts[0] ?? '')[0] ?? '') +
      (parts.length > 1 ? (Array.from(parts[parts.length - 1])[0] ?? '') : '')
    );
  }

  canManageUser(user: { roles: string[] }): boolean {
    return this.auth.isSuperAdmin() || !user.roles.includes('Super Admin');
  }

  openEditor(
    mode: 'create' | 'edit' | 'password' | 'view' | 'deactivate',
    user: AdminUser | null = null,
  ): void {
    if (this.saving() || (user && mode !== 'view' && !this.canManageUser(user))) return;
    if (this.navigation.isOpen()) this.closeMenu();
    this.editorMode.set(mode);
    this.selectedUser.set(user);
    this.userForm.reset({
      firstName: user?.firstName ?? '',
      middleName: user?.middleName ?? '',
      lastName: user?.lastName ?? '',
      email: user?.email ?? '',
      mobileNumber: user?.mobileNumber ?? '',
      role:
        (user?.roles.find((role) => this.roles.includes(role as FixedRole)) as FixedRole) ?? 'User',
      isActive: user?.isActive ?? true,
    });
    this.passwordForm.reset();
    this.tab.set('users');
  }

  closeEditor(): void {
    if (this.saving()) return;
    this.editorDialog?.close();
    this.editorMode.set(null);
    this.passwordForm.reset();
  }

  cancelEditor(event: Event): void {
    event.preventDefault();
    this.closeEditor();
  }

  deactivateUser(): void {
    const user = this.selectedUser();
    if (this.saving() || this.editorMode() !== 'deactivate' || !user || !user.isActive) return;
    this.saving.set(true);
    this.http
      .post<{ message: string }>(`/api/admin/users/${user.id}/deactivate`, {
        revision: user.revision,
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.saving.set(false)),
      )
      .subscribe({
        next: (result) => {
          this.editorDialog?.close();
          this.editorMode.set(null);
          this.toast.success(result.message);
          if (user.id === this.auth.user()?.id) this.auth.clearAfterAccountChange();
          else this.load();
        },
        error: (error: unknown) => this.toast.error(apiError(error)),
      });
  }

  saveUser(): void {
    if (this.saving()) return;
    const mode = this.editorMode();
    if (mode !== 'create' && mode !== 'edit' && mode !== 'password') return;
    if (mode !== 'password') this.userForm.markAllAsTouched();
    if (mode !== 'edit') this.passwordForm.markAllAsTouched();
    if (
      (mode !== 'password' && this.userForm.invalid) ||
      (mode !== 'edit' && this.passwordForm.invalid)
    ) {
      this.toast.warning(this.invalidFieldMessage(mode));
      return;
    }
    const selected = this.selectedUser();
    const value = this.userForm.getRawValue();
    const user = {
      ...value,
      ...normalizePersonalNames(value),
      email: value.email.trim(),
      revision: selected?.revision ?? 0,
    };
    const temporaryPassword = this.passwordForm.controls.temporaryPassword.value;
    const operation =
      mode === 'create'
        ? this.http.post<{ message: string }>('/api/admin/users', { user, temporaryPassword })
        : mode === 'edit'
          ? this.http.put<{ message: string }>(`/api/admin/users/${selected!.id}`, user)
          : this.http.post<{ message: string }>(`/api/admin/users/${selected!.id}/password`, {
              temporaryPassword,
              revision: selected!.revision,
            });
    this.saving.set(true);
    operation
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.saving.set(false)),
      )
      .subscribe({
        next: (result) => {
          this.editorDialog?.close();
          this.editorMode.set(null);
          this.passwordForm.reset();
          this.toast.success(result.message);
          if (selected?.id === this.auth.user()?.id) {
            this.auth.clearAfterAccountChange();
          } else {
            this.load();
          }
        },
        error: (error: unknown) => this.toast.error(apiError(error)),
      });
  }

  private invalidFieldMessage(mode: 'create' | 'edit' | 'password'): string {
    if (mode !== 'password') {
      const labels: Record<string, string> = {
        firstName: 'First name',
        middleName: 'Middle name',
        lastName: 'Last name',
        email: 'Email',
        mobileNumber: 'Mobile number',
        role: 'Role',
      };
      for (const [name, control] of Object.entries(this.userForm.controls)) {
        if (!control.invalid) continue;
        const label = labels[name] ?? name;
        return control.errors?.['required'] ? `${label} is required.` : `${label} is not valid.`;
      }
    }
    return 'Temporary password is missing or does not meet the password requirements.';
  }

  userStatus(user: AdminUser): string {
    if (!user.isActive) return 'Disabled';
    if (user.lockoutEnd && Date.parse(user.lockoutEnd) > Date.now()) return 'Locked';
    return user.verificationPending ? 'Verification pending' : 'Active';
  }

  userVerification(user: AdminUser): string {
    if (user.isManagedAccount) return 'Admin-managed (contact unverified unless shown verified)';
    if (user.isDevelopmentMobileAccount)
      return user.mobileVerified ? 'Mobile test only' : 'Mobile test pending';
    if (user.emailVerified) return 'Email verified';
    return user.verificationPending ? 'Email pending' : 'Legacy account';
  }

  actionLabel(action: string): string {
    switch (action) {
      case 'LoginSucceeded':
        return 'Signed in';
      case 'LoginRejected':
        return 'Incorrect password';
      case 'TokenRefreshed':
        return 'Session refreshed';
      case 'SessionsReplaced':
        return 'Previous sessions signed out';
      case 'Logout':
        return 'Signed out';
      case 'AdminAccess':
        return 'Admin API access';
      case 'UserCreated':
        return 'User created';
      case 'UserUpdated':
        return 'User updated';
      case 'UserDeactivated':
        return 'User deactivated';
      case 'PasswordReset':
        return 'Admin password reset';
      case 'PasswordChanged':
        return 'Profile password changed';
      default:
        return action;
    }
  }

  logout(): void {
    if (this.signingOut()) return;
    this.signingOut.set(true);
    this.logoutError.set('');
    this.auth
      .logout()
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.signingOut.set(false)),
      )
      .subscribe({
        next: () => void this.router.navigate(['/login']),
        error: (error: unknown) => this.logoutError.set(apiError(error)),
      });
  }
}
