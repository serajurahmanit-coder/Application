import { HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  ElementRef,
  ViewChild,
  afterRenderEffect,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  AbstractControl,
  FormControl,
  FormGroup,
  ReactiveFormsModule,
  Validators,
} from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService, Credentials } from '../auth/auth.service';
import { apiError } from '../auth/api-error';
import { emailValidators, mobileNumberValidator } from '../auth/validators';
import { BrandPanel } from './brand-panel.component';
import {
  personalNameControls,
  personalNameFields,
  personalNameHelp,
  normalizePersonalNames,
} from '../auth/personal-names';

type Field =
  | 'firstName'
  | 'middleName'
  | 'lastName'
  | 'userId'
  | 'email'
  | 'mobileNumber'
  | 'password'
  | 'confirmPassword';

@Component({
  selector: 'app-auth-page',
  imports: [ReactiveFormsModule, RouterLink, BrandPanel],
  templateUrl: './auth-page.component.html',
  styleUrl: './session-login-dialog.css',
})
export class AuthPage {
  @ViewChild('sessionDialog', { static: true })
  private sessionDialog!: ElementRef<HTMLDialogElement>;
  @ViewChild('authSubmit', { static: true })
  private authSubmit!: ElementRef<HTMLButtonElement>;
  private pendingCredentials: Credentials | null = null;
  readonly sessionConflict = signal(false);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly destroyRef = inject(DestroyRef);
  readonly signup = this.route.snapshot.data['signup'] === true;
  readonly verified = this.route.snapshot.queryParamMap.has('verified');
  readonly mobileVerified = this.route.snapshot.queryParamMap.get('verified') === 'mobile-test';
  readonly expired = this.route.snapshot.queryParamMap.has('expired');
  readonly accountChanged = this.route.snapshot.queryParamMap.has('changed');
  readonly busy = signal(false);
  readonly error = signal('');
  readonly showPassword = signal(false);
  readonly nameFields = personalNameFields;
  readonly nameHelp = personalNameHelp;
  readonly form = new FormGroup(
    {
      ...personalNameControls(),
      // Login accepts an email or an automatically generated/existing user ID.
      userId: new FormControl('', {
        nonNullable: true,
        validators: this.signup ? [] : [Validators.required, Validators.maxLength(100)],
      }),
      email: new FormControl('', {
        nonNullable: true,
        validators: this.signup ? emailValidators : [],
      }),
      mobileNumber: new FormControl('', {
        nonNullable: true,
        validators: this.signup ? [Validators.required, mobileNumberValidator] : [],
      }),
      password: new FormControl('', {
        nonNullable: true,
        validators: [
          Validators.required,
          Validators.maxLength(1024),
          ...(this.signup ? [Validators.minLength(12)] : []),
        ],
      }),
      confirmPassword: new FormControl('', {
        nonNullable: true,
        validators: this.signup ? [Validators.required] : [],
      }),
    },
    {
      validators: (control: AbstractControl) =>
        this.signup && control.get('password')?.value !== control.get('confirmPassword')?.value
          ? { passwordMismatch: true }
          : null,
    },
  );

  constructor() {
    if (!this.signup) {
      for (const field of this.nameFields) this.form.controls[field.key].disable();
    }
    afterRenderEffect(() => {
      const dialog = this.sessionDialog.nativeElement;
      if (this.sessionConflict()) {
        if (!dialog.open) dialog.showModal();
      } else if (dialog.open) {
        dialog.close();
        this.authSubmit.nativeElement.focus();
      }
    });
  }

  invalid(field: Field): boolean {
    const control = this.form.controls[field];
    return (
      control.touched &&
      (control.invalid || (field === 'confirmPassword' && this.form.hasError('passwordMismatch')))
    );
  }

  submit(): void {
    if (this.busy() || this.sessionConflict()) return;
    this.error.set('');
    this.form.markAllAsTouched();
    if (this.form.invalid) return;
    this.busy.set(true);
    const value = this.form.getRawValue();
    if (this.signup) {
      const email = value.email.trim();
      this.auth
        .signup({
          ...normalizePersonalNames(value),
          email,
          mobileNumber: value.mobileNumber,
          password: value.password,
          confirmPassword: value.confirmPassword,
        })
        .pipe(
          takeUntilDestroyed(this.destroyRef),
          finalize(() => this.busy.set(false)),
        )
        .subscribe({
          next: (response) => {
            if (response.verificationMethod === 'mobile-test') {
              void this.router.navigate(['/verify-mobile'], { state: { email } });
            } else {
              this.goToVerification(email, 'sent');
            }
          },
          error: (error: unknown) =>
            error instanceof HttpErrorResponse && error.status === 503
              ? this.goToVerification(email, 'sendFailed')
              : this.error.set(apiError(error)),
        });
      return;
    }
    this.login({ userId: value.userId, password: value.password });
  }

  cancelSessionLogin(event?: Event): void {
    event?.preventDefault();
    if (this.busy()) return;
    this.closeSessionDialog();
  }

  stayLogin(): void {
    if (this.busy() || !this.pendingCredentials) return;
    this.busy.set(true);
    this.error.set('');
    this.login({ ...this.pendingCredentials, replaceExistingSessions: true });
  }

  private closeSessionDialog(): void {
    this.sessionConflict.set(false);
    this.pendingCredentials = null;
  }

  private login(credentials: Credentials): void {
    this.auth
      .login(credentials)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.busy.set(false)),
      )
      .subscribe({
        next: () => {
          this.closeSessionDialog();
          void this.router.navigate([this.auth.landingPage()]);
        },
        error: (error: unknown) => {
          if (error instanceof HttpErrorResponse && error.status === 409) {
            const problem: unknown = error.error;
            if (
              typeof problem === 'object' &&
              problem !== null &&
              'code' in problem &&
              problem.code === 'alreadyLoggedIn'
            ) {
              this.pendingCredentials = credentials;
              this.sessionConflict.set(true);
              return;
            }
          }
          this.closeSessionDialog();
          if (error instanceof HttpErrorResponse && error.status === 403) {
            const problem: unknown = error.error;
            if (
              typeof problem === 'object' &&
              problem !== null &&
              'verificationMethod' in problem &&
              problem.verificationMethod === 'mobile-test'
            ) {
              void this.router.navigate(['/verify-mobile'], {
                state: { email: credentials.userId.trim() },
              });
            } else {
              this.goToVerification(credentials.userId.trim(), 'unverified');
            }
          } else {
            this.error.set(apiError(error));
          }
        },
      });
  }

  // The email travels in navigation state, not the URL, so it stays out of history and logs.
  private goToVerification(email: string, reason: 'sent' | 'sendFailed' | 'unverified'): void {
    void this.router.navigate(['/verify-email'], { state: { email, reason } });
  }
}
