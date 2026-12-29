import { HttpClient } from '@angular/common/http';
import { DatePipe } from '@angular/common';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService } from '../auth/auth.service';
import { apiError } from '../auth/api-error';

interface Forecast {
  date: string;
  temperatureC: number;
  temperatureF: number;
  summary: string | null;
}

@Component({
  selector: 'app-home-page',
  imports: [DatePipe, RouterLink],
  templateUrl: './home-page.component.html',
})
export class HomePage {
  readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  readonly forecasts = signal<Forecast[]>([]);
  readonly loading = signal(false);
  readonly loaded = signal(false);
  readonly signingOut = signal(false);
  readonly dataError = signal('');
  readonly logoutError = signal('');
  readonly today = new Date();
  readonly adminAccessDenied = signal(false);

  constructor() {
    inject(ActivatedRoute)
      .queryParamMap.pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((parameters) => this.adminAccessDenied.set(parameters.has('denied')));
    this.loadForecasts();
  }

  loadForecasts(): void {
    if (this.loading()) return;
    this.loading.set(true);
    this.dataError.set('');
    this.http
      .get<Forecast[]>('/core/WeatherForecast')
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: (forecasts) => {
          this.forecasts.set(forecasts);
          this.loaded.set(true);
        },
        error: (error: unknown) => this.dataError.set(apiError(error)),
      });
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
        next: () => {
          void this.router.navigate(['/login']);
        },
        error: (error: unknown) => this.logoutError.set(apiError(error)),
      });
  }
}
