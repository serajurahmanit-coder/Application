import { HttpClient } from '@angular/common/http';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { apiError } from '../auth/api-error';
import { AuthService } from '../auth/auth.service';
import { emailValidators, mobileNumberValidator } from '../auth/validators';
import {
  personalNameControls,
  personalNameFields,
  personalNameHelp,
  normalizePersonalNames,
} from '../auth/personal-names';

interface PasswordChangeResponse {
  passwordChanged: boolean;
  notificationSent: boolean;
  message: string;
}

@Component({
  selector: 'app-profile-page',
  imports: [ReactiveFormsModule, RouterLink],
  templateUrl: './profile-page.component.html',
  styles: `
    :host {
      display: block;
      padding: 24px;
    }
    .profile-shell {
      max-width: 700px;
      margin: 0 auto;
    }
    .profile-form {
      display: grid;
      gap: 20px;
      padding: 24px;
    }
    .profile-heading {
      margin: 28px 0;
    }
    .profile-heading p {
      color: var(--muted);
      line-height: 1.7;
    }
    .profile-contact {
      overflow-wrap: anywhere;
    }
    @media (max-width: 650px) {
      :host {
        padding: 16px;
      }
    }
  `,
})
export class ProfilePage {
  readonly auth = inject(AuthService);
  private readonly route = inject(ActivatedRoute);
  readonly section =
    this.route.snapshot.queryParamMap.get('section') === 'manage' && this.auth.isAdmin()
      ? 'manage'
      : 'password';
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly result = signal<PasswordChangeResponse | null>(null);
  readonly nameFields = personalNameFields;
  readonly nameHelp = personalNameHelp;
  readonly profileForm = new FormGroup({
    ...personalNameControls(this.auth.user()),
    email: new FormControl(this.auth.user()?.email ?? '', {
      nonNullable: true,
      validators: emailValidators,
    }),
    mobileNumber: new FormControl(this.auth.user()?.mobileNumber ?? '', {
      nonNullable: true,
      validators: [Validators.required, Validators.maxLength(25), mobileNumberValidator],
    }),
  });
  readonly form = new FormGroup(
    {
      currentPassword: new FormControl('', {
        nonNullable: true,
        validators: [Validators.required, Validators.maxLength(1024)],
      }),
      newPassword: new FormControl('', {
        nonNullable: true,
        validators: [Validators.required, Validators.minLength(12), Validators.maxLength(1024)],
      }),
      confirmPassword: new FormControl('', {
        nonNullable: true,
        validators: [Validators.required],
      }),
    },
    {
      validators: (form) => {
        if (form.get('newPassword')?.value !== form.get('confirmPassword')?.value)
          return { mismatch: true };
        return form.get('currentPassword')?.value === form.get('newPassword')?.value
          ? { reused: true }
          : null;
      },
    },
  );

  saveProfile(): void {
    if (this.busy() || !this.auth.isAdmin()) return;
    this.error.set('');
    this.profileForm.markAllAsTouched();
    if (this.profileForm.invalid) return;
    const user = this.auth.user();
    if (!user || user.revision === undefined) {
      this.error.set('Your profile is out of date. Sign in again before editing.');
      return;
    }
    const value = this.profileForm.getRawValue();
    this.busy.set(true);
    this.http
      .put<{ message: string }>(`/api/admin/users/${user.id}`, {
        ...normalizePersonalNames(value),
        email: value.email.trim(),
        mobileNumber: value.mobileNumber,
        role: this.auth.user()?.roles?.[0] ?? 'User',
        isActive: true,
        revision: user.revision,
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.busy.set(false)),
      )
      .subscribe({
        next: () => this.auth.clearAfterAccountChange(),
        error: (error: unknown) => this.error.set(apiError(error)),
      });
  }

  submit(): void {
    if (this.busy() || this.result()) return;
    this.error.set('');
    this.form.markAllAsTouched();
    if (this.form.invalid) return;
    this.busy.set(true);
    this.http
      .post<PasswordChangeResponse>('/api/auth/change-password', this.form.getRawValue())
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.busy.set(false)),
      )
      .subscribe({
        next: (result) => {
          this.result.set(result);
          this.form.reset();
          this.auth.clearAfterPasswordChange();
        },
        error: (error: unknown) => this.error.set(apiError(error)),
      });
  }
}
