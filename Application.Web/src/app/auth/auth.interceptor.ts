import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, switchMap, throwError } from 'rxjs';
import { AuthService } from './auth.service';

export const authInterceptor: HttpInterceptorFn = (request, next) => {
  if (
    request.url !== '/api/auth/me' &&
    request.url !== '/api/auth/change-password' &&
    !request.url.startsWith('/core/') &&
    !request.url.startsWith('/api/billing/') &&
    !request.url.startsWith('/api/admin/')
  )
    return next(request);
  const auth = inject(AuthService);
  return auth.accessToken().pipe(
    switchMap((token) => next(request.clone({ setHeaders: { Authorization: `Bearer ${token}` } }))),
    catchError((error: unknown) => {
      if (error instanceof HttpErrorResponse && error.status === 401) auth.expire();
      return throwError(() => error);
    }),
  );
};
