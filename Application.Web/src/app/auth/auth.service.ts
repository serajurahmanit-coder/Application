import { HttpClient, HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { FixedRole, roleLanding } from './roles';
import { PersonalNames, userDisplayName } from './personal-names';
import {
  Observable,
  catchError,
  finalize,
  map,
  of,
  shareReplay,
  switchMap,
  tap,
  throwError,
} from 'rxjs';

export interface Credentials {
  userId: string;
  password: string;
  replaceExistingSessions?: boolean;
}
export interface SignupRequest {
  firstName: string;
  middleName: string | null;
  lastName: string;
  email: string;
  mobileNumber: string;
  password: string;
  confirmPassword: string;
}
export interface SignupResponse {
  email: string;
  codeExpiresAt: string;
  verificationMethod?: 'email' | 'mobile-test';
  developmentCode?: string | null;
  mobileNumber?: string | null;
}
export interface UserProfile extends PersonalNames {
  id: string;
  userId: string;
  email?: string | null;
  mobileNumber?: string | null;
  emailVerified?: boolean;
  mobileVerified?: boolean;
  isDevelopmentMobileAccount?: boolean;
  roles?: string[];
  permissions?: string[];
  revision?: number;
}
export interface TokenResponse {
  accessToken: string;
  accessTokenExpiresAt: string;
  refreshToken: string;
  refreshTokenExpiresAt: string;
  tokenType: string;
}

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly session = signal<TokenResponse | null>(null);
  private readonly currentUser = signal<UserProfile | null>(null);
  private refreshRequest?: Observable<string>;
  private readonly latestMobileChallenge = signal<SignupResponse | null>(null);
  readonly mobileChallenge = this.latestMobileChallenge.asReadonly();
  readonly user = this.currentUser.asReadonly();
  readonly displayName = computed(() => userDisplayName(this.currentUser()));
  readonly tokens = this.session.asReadonly();
  readonly isSuperAdmin = computed(() => this.hasRole('Super Admin'));
  readonly isAdmin = computed(() => this.hasRole('Super Admin', 'Admin'));
  readonly landingPage = computed(() => {
    const role = this.currentUser()?.roles?.find((value) => value in roleLanding) as
      FixedRole | undefined;
    return role ? roleLanding[role] : '/home';
  });
  hasRole(...roles: FixedRole[]): boolean {
    return roles.some((role) => this.currentUser()?.roles?.includes(role));
  }

  signup(request: SignupRequest): Observable<SignupResponse> {
    return this.http
      .post<SignupResponse>('/api/auth/signup', request)
      .pipe(
        tap((response) =>
          this.latestMobileChallenge.set(
            response.verificationMethod === 'mobile-test' ? response : null,
          ),
        ),
      );
  }

  verifyMobile(email: string, code: string): Observable<void> {
    return this.http
      .post<void>('/api/auth/verify-mobile', { email, code })
      .pipe(tap(() => this.latestMobileChallenge.set(null)));
  }

  resendMobile(email: string): Observable<SignupResponse | null> {
    return this.http.post<SignupResponse | null>('/api/auth/resend-mobile', { email }).pipe(
      tap((response) => {
        if (response) this.latestMobileChallenge.set(response);
      }),
    );
  }

  verifyEmail(email: string, code: string): Observable<void> {
    return this.http.post<void>('/api/auth/verify-email', { email, code });
  }

  resendVerification(email: string): Observable<void> {
    return this.http.post<void>('/api/auth/resend-verification', { email });
  }

  login(request: Credentials): Observable<UserProfile> {
    return this.http.post<TokenResponse>('/api/auth/login', request).pipe(
      tap((tokens) => this.session.set(tokens)),
      switchMap((tokens) =>
        this.http.get<UserProfile>('/api/auth/me', {
          headers: new HttpHeaders({ Authorization: `Bearer ${tokens.accessToken}` }),
        }),
      ),
      tap((user) => this.currentUser.set(user)),
      catchError((error: unknown) => {
        this.clear();
        return throwError(() => error);
      }),
    );
  }

  accessToken(): Observable<string> {
    const session = this.session();
    if (!session) return throwError(() => new Error('Please sign in to continue.'));
    if (Date.parse(session.accessTokenExpiresAt) > Date.now()) return of(session.accessToken);
    if (Date.parse(session.refreshTokenExpiresAt) <= Date.now()) {
      this.expire();
      return throwError(() => new Error('Your session expired. Please sign in again.'));
    }
    if (!this.refreshRequest) {
      this.refreshRequest = this.http
        .post<TokenResponse>('/api/auth/refresh', { refreshToken: session.refreshToken })
        .pipe(
          map((tokens) => {
            if (this.session() !== session)
              throw new Error('The session has changed. Please sign in again.');
            this.session.set(tokens);
            return tokens.accessToken;
          }),
          catchError((error: unknown) => {
            if (
              error instanceof HttpErrorResponse &&
              error.status === 401 &&
              this.session() === session
            )
              this.expire();
            return throwError(() => error);
          }),
          finalize(() => {
            this.refreshRequest = undefined;
          }),
          shareReplay({ bufferSize: 1, refCount: false }),
        );
    }
    return this.refreshRequest;
  }

  logout(): Observable<void> {
    const session = this.session();
    if (!session) return of(undefined);
    return this.http
      .post<void>('/api/auth/logout', { refreshToken: session.refreshToken })
      .pipe(tap(() => this.clear()));
  }

  expire(): void {
    this.clear();
    void this.router.navigate(['/login'], { queryParams: { expired: '1' } });
  }

  clearAfterAccountChange(): void {
    this.clear();
    void this.router.navigate(['/login'], { queryParams: { changed: '1' } });
  }

  clearAfterPasswordChange(): void {
    this.clear();
  }

  private clear(): void {
    this.session.set(null);
    this.currentUser.set(null);
  }
}
