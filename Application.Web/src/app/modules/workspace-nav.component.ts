import { Component, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { AuthService } from '../auth/auth.service';
import { ToastService } from '../shared/toast.service';
import { apiError } from '../auth/api-error';
import { AdminNavigation } from '../pages/admin-navigation.component';
@Component({
  selector: 'app-workspace-nav',
  imports: [RouterLink, AdminNavigation],
  template: `<div class="dashboard">
    <div class="dashboard-main">
      <header class="dashboard-topbar">
        <div class="admin-header-brand">
          <app-admin-navigation
            (opened)="profileMenuOpen.set(false)"
            (records)="navigateToUsers($event)"
            (createUser)="navigateToUsers('users', true)"
          />
          <span
            ><span class="breadcrumb">Workspace <span>/</span></span> {{ title() }}</span
          >
        </div>
        <div class="topbar-actions admin-profile-wrapper">
          <button
            #profileButton
            type="button"
            class="user-avatar profile-toggle"
            aria-label="Profile menu"
            aria-controls="workspace-profile-menu"
            [attr.aria-expanded]="profileMenuOpen()"
            (click)="profileMenuOpen.set(!profileMenuOpen())"
          >
            <svg
              aria-hidden="true"
              width="21"
              height="21"
              viewBox="0 0 24 24"
              fill="none"
              stroke="currentColor"
              stroke-width="1.8"
              stroke-linecap="round"
              stroke-linejoin="round"
            >
              <circle cx="12" cy="8" r="3.5"></circle>
              <path d="M5 20a7 7 0 0 1 14 0"></path>
            </svg>
          </button>
          @if (profileMenuOpen()) {
            <nav
              id="workspace-profile-menu"
              class="profile-menu"
              aria-label="Profile"
              (keydown.escape)="profileMenuOpen.set(false); profileButton.focus()"
            >
              <strong>{{ auth.displayName() }}</strong>
              <a routerLink="/subscription">My subscription</a>
              <a routerLink="/profile" [queryParams]="{ section: 'manage' }">Manage profile</a>
              <a routerLink="/profile" [queryParams]="{ section: 'password' }">Change password</a>
              <button type="button" (click)="logout()" [disabled]="signingOut">
                {{ signingOut ? 'Signing out...' : 'Sign out' }}
              </button>
            </nav>
          }
        </div>
      </header>
      <ng-content />
    </div>
  </div>`,
  styleUrl: '../pages/admin-page.component.css',
})
export class WorkspaceNav {
  readonly auth = inject(AuthService);
  readonly title = input.required<string>();
  readonly profileMenuOpen = signal(false);
  private readonly router = inject(Router);
  private readonly toast = inject(ToastService);
  signingOut = false;
  navigateToUsers(section: 'activity' | 'users', create = false): void {
    void this.router.navigate(['/admin'], {
      queryParams: { section, ...(create ? { action: 'add' } : {}) },
    });
  }
  logout(): void {
    if (this.signingOut) return;
    this.signingOut = true;
    this.auth.logout().subscribe({
      next: () => {
        this.signingOut = false;
        void this.router.navigate(['/login']);
      },
      error: (error: unknown) => {
        this.signingOut = false;
        this.toast.error(apiError(error));
      },
    });
  }
}
