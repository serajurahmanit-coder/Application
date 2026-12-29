import { HttpErrorResponse } from '@angular/common/http';
import { Location } from '@angular/common';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService } from '../auth/auth.service';
import { apiError } from '../auth/api-error';
import { emailValidators } from '../auth/validators';
import { BrandPanel } from './brand-panel.component';

type Reason = 'sent' | 'sendFailed' | 'unverified';
const resendCooldownSeconds = 60;

@Component({
  selector: 'app-verify-email-page',
  imports: [ReactiveFormsModule, RouterLink, BrandPanel],
  templateUrl: './verify-email-page.component.html',
})
export class VerifyEmailPage {
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly navigation = inject(Location).getState() as {
    email?: unknown;
    reason?: unknown;
  } | null;
  private timer?: ReturnType<typeof setInterval>;
  readonly reason: Reason | null =
    (['sent', 'sendFailed', 'unverified'] as const).find(
      (reason) => reason === this.navigation?.reason,
    ) ?? null;
  readonly busy = signal(false);
  readonly resending = signal(false);
  readonly error = signal(
    this.reason === 'sendFailed'
      ? "Your account was created, but we couldn't send the verification email. Request a new code."
      : '',
  );
  readonly info = signal('');
  readonly cooldown = signal(0);
  readonly form = new FormGroup({
    email: new FormControl(
      typeof this.navigation?.email === 'string' ? this.navigation.email : '',
      { nonNullable: true, validators: emailValidators },
    ),
    code: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.pattern(/^[0-9]{6}$/)],
    }),
  });

  constructor() {
    if (this.reason === 'sent') this.startCooldown();
    this.destroyRef.onDestroy(() => clearInterval(this.timer));
  }

  invalid(field: 'email' | 'code'): boolean {
    const control = this.form.controls[field];
    return control.touched && control.invalid;
  }

  onCodeInput(): void {
    const control = this.form.controls.code;
    const digits = control.value.replace(/\D/g, '').slice(0, 6);
    if (digits !== control.value) control.setValue(digits);
  }

  verify(): void {
    if (this.busy()) return;
    this.error.set('');
    this.info.set('');
    this.form.markAllAsTouched();
    if (this.form.invalid) return;
    this.busy.set(true);
    const { email, code } = this.form.getRawValue();
    this.auth
      .verifyEmail(email.trim(), code)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.busy.set(false)),
      )
      .subscribe({
        next: () => void this.router.navigate(['/login'], { queryParams: { verified: '1' } }),
        error: (error: unknown) => {
          this.form.controls.code.reset();
          this.error.set(apiError(error));
        },
      });
  }

  resend(): void {
    if (this.resending() || this.cooldown() > 0) return;
    this.error.set('');
    this.info.set('');
    const email = this.form.controls.email;
    email.markAsTouched();
    if (email.invalid) return;
    this.resending.set(true);
    this.auth
      .resendVerification(email.value.trim())
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.resending.set(false)),
      )
      .subscribe({
        next: () => {
          this.info.set('If this email still needs verification, a new code is on its way.');
          this.startCooldown();
        },
        error: (error: unknown) =>
          this.error.set(
            error instanceof HttpErrorResponse && error.status === 503
              ? "We couldn't send the verification email. Try again shortly."
              : apiError(error),
          ),
      });
  }

  private startCooldown(): void {
    clearInterval(this.timer);
    this.cooldown.set(resendCooldownSeconds);
    this.timer = setInterval(() => {
      this.cooldown.update((seconds) => seconds - 1);
      if (this.cooldown() <= 0) clearInterval(this.timer);
    }, 1000);
  }
}
