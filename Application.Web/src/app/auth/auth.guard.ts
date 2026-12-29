import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { FixedRole } from './roles';
import { AuthService } from './auth.service';

export const authGuard: CanActivateFn = () => {
  const auth = inject(AuthService);
  return auth.tokens() !== null || inject(Router).createUrlTree(['/login']);
};

export const adminGuard: CanActivateFn = () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  if (!auth.tokens()) return router.createUrlTree(['/login']);
  return auth.isAdmin() || router.createUrlTree(['/home'], { queryParams: { denied: '1' } });
};

export const generalUserGuard: CanActivateFn = () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  if (!auth.tokens()) return router.createUrlTree(['/login']);
  return auth.landingPage() === '/home' || router.createUrlTree([auth.landingPage()]);
};

export function rolesGuard(...roles: FixedRole[]): CanActivateFn {
  return () => {
    const auth = inject(AuthService);
    const router = inject(Router);
    if (!auth.tokens()) return router.createUrlTree(['/login']);
    return (
      auth.hasRole(...roles) ||
      router.createUrlTree([auth.landingPage()], { queryParams: { denied: '1' } })
    );
  };
}
