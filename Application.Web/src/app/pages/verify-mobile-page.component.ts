import { Location } from '@angular/common';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService } from '../auth/auth.service';
import { apiError } from '../auth/api-error';
import { emailValidators } from '../auth/validators';
import { BrandPanel } from './brand-panel.component';

@Component({
  selector: 'app-verify-mobile-page',
  imports: [ReactiveFormsModule, RouterLink, BrandPanel],
  templateUrl: './verify-mobile-page.component.html',
})
export class VerifyMobilePage {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly navigation: unknown = inject(Location).getState();
  private timer?: ReturnType<typeof setInterval>;
  readonly challenge = this.auth.mobileChallenge;
  readonly initialEmail =
    typeof this.navigation === 'object' &&
    this.navigation !== null &&
    'email' in this.navigation &&
    typeof this.navigation.email === 'string'
      ? this.navigation.email
      : '';
  readonly error = signal('');
  readonly info = signal('');
  readonly busy = signal(false);
  readonly cooldown = signal(0);
  readonly emailValue = signal(this.initialEmail);
  readonly shownChallenge = computed(() => {
    const challenge = this.challenge();
    return challenge?.email.toUpperCase() === this.emailValue().trim().toUpperCase()
      ? challenge
      : null;
  });
  readonly form = new FormGroup({
    email: new FormControl(this.initialEmail, { nonNullable: true, validators: emailValidators }),
    code: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.pattern(/^[0-9]{6}$/)],
    }),
  });

  constructor() {
    const challenge = this.shownChallenge();
    if (challenge) {
      const remaining = Math.ceil(
        (Date.parse(challenge.codeExpiresAt) - 9 * 60_000 - Date.now()) / 1000,
      );
      if (remaining > 0) this.startCooldown(Math.min(remaining, 60));
    }
    this.form.controls.email.valueChanges
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((email) => this.emailValue.set(email));
    this.destroyRef.onDestroy(() => clearInterval(this.timer));
  }

  verify(): void {
    if (this.busy()) return;
    this.error.set('');
    this.form.markAllAsTouched();
    if (this.form.invalid) return;
    this.busy.set(true);
    const { email, code } = this.form.getRawValue();
    this.auth
      .verifyMobile(email.trim(), code)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.busy.set(false)),
      )
      .subscribe({
        next: () =>
          void this.router.navigate(['/login'], { queryParams: { verified: 'mobile-test' } }),
        error: (error: unknown) => this.error.set(apiError(error)),
      });
  }

  resend(): void {
    if (this.busy() || this.cooldown() > 0) return;
    this.error.set('');
    this.info.set('');
    const email = this.form.controls.email;
    email.markAsTouched();
    if (email.invalid) return;
    this.busy.set(true);
    this.auth
      .resendMobile(email.value.trim())
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.busy.set(false)),
      )
      .subscribe({
        next: (response) => {
          this.info.set(
            response
              ? 'New test code generated. The previous code no longer works.'
              : 'No new code issued. Wait 60 seconds; check that this account needs mobile test verification.',
          );
          this.startCooldown(60);
        },
        error: (error: unknown) => this.error.set(apiError(error)),
      });
  }

  private startCooldown(seconds: number): void {
    clearInterval(this.timer);
    this.cooldown.set(seconds);
    this.timer = setInterval(() => {
      this.cooldown.update((value) => Math.max(0, value - 1));
      if (this.cooldown() === 0) clearInterval(this.timer);
    }, 1000);
  }
}
