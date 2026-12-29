import { Routes } from '@angular/router';
import { adminGuard, authGuard, generalUserGuard, rolesGuard } from './auth/auth.guard';

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'home' },
  {
    path: 'login',
    title: 'Sign in | Workspace',
    loadComponent: () => import('./pages/auth-page.component').then((m) => m.AuthPage),
  },
  {
    path: 'signup',
    title: 'Create account | Workspace',
    data: { signup: true },
    loadComponent: () => import('./pages/auth-page.component').then((m) => m.AuthPage),
  },
  {
    path: 'verify-email',
    title: 'Verify email | Workspace',
    loadComponent: () =>
      import('./pages/verify-email-page.component').then((m) => m.VerifyEmailPage),
  },
  {
    path: 'verify-mobile',
    title: 'Mobile test verification | Workspace',
    loadComponent: () =>
      import('./pages/verify-mobile-page.component').then((m) => m.VerifyMobilePage),
  },
  {
    path: 'admin',
    title: 'Admin dashboard | Workspace',
    canActivate: [adminGuard],
    loadComponent: () => import('./pages/admin-page.component').then((m) => m.AdminPage),
  },
  {
    path: 'admin/subscriptions',
    title: 'Subscription management | Workspace',
    canActivate: [rolesGuard('Super Admin')],
    loadComponent: () =>
      import('./billing/billing-admin-page.component').then((m) => m.BillingAdminPage),
  },
  {
    path: 'subscription',
    title: 'My subscription | Workspace',
    canActivate: [authGuard],
    loadComponent: () =>
      import('./billing/subscription-page.component').then((m) => m.SubscriptionPage),
  },
  {
    path: 'profile',
    title: 'My profile | Workspace',
    canActivate: [authGuard],
    loadComponent: () => import('./pages/profile-page.component').then((m) => m.ProfilePage),
  },
  {
    path: 'home',
    title: 'My dashboard | Workspace',
    canActivate: [generalUserGuard],
    loadComponent: () => import('./pages/home-page.component').then((m) => m.HomePage),
  },
  {
    path: 'permissions',
    title: 'Role permissions | Workspace',
    canActivate: [rolesGuard('Super Admin')],
    loadComponent: () =>
      import('./modules/permissions-page.component').then((m) => m.PermissionsPage),
  },
  {
    path: 'customers',
    title: 'Customers | Workspace',
    canActivate: [rolesGuard('Super Admin', 'Manager')],
    loadComponent: () => import('./modules/customers-page.component').then((m) => m.CustomersPage),
  },
  {
    path: 'tickets',
    title: 'Tickets | Workspace',
    canActivate: [rolesGuard('Super Admin', 'Support', 'User')],
    loadComponent: () => import('./modules/tickets-page.component').then((m) => m.TicketsPage),
  },
  {
    path: 'payments',
    title: 'Payments & reports | Workspace',
    canActivate: [rolesGuard('Super Admin', 'Accountant')],
    loadComponent: () => import('./modules/payments-page.component').then((m) => m.PaymentsPage),
  },
  { path: '**', redirectTo: 'home' },
];
