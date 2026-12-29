import { Component } from '@angular/core';
import { fixedRoles, FixedRole, rolePermissions } from '../auth/roles';
import { WorkspaceNav } from './workspace-nav.component';
@Component({
  selector: 'app-permissions-page',
  imports: [WorkspaceNav],
  styleUrl: './modules.css',
  template: ` <app-workspace-nav title="Role permissions"
    ><main class="module-shell">
      <div class="module-heading">
        <div>
          <span class="eyebrow">SECURITY &amp; ACCESS</span>
          <h1>Role permissions</h1>
          <p>Six fixed roles. Clear responsibilities across your workspace.</p>
        </div>
        <span class="status-pill">Read-only policy</span>
      </div>
      <p class="permission-note">
        Permissions are fixed and enforced by the APIs. This overview cannot change access. Super
        Admin has full access; Admin manages users only and cannot administer billing.
      </p>
      <section class="data-panel module-panel" aria-label="Fixed role permission matrix">
        <div class="table-scroll">
          <table class="permission-table">
            <caption class="sr-only">
              Fixed workspace permissions by role
            </caption>
            <thead>
              <tr>
                <th scope="col">Role</th>
                <th scope="col">Responsibility</th>
                @for (module of modules; track module) {
                  <th scope="col">{{ module }}</th>
                }
              </tr>
            </thead>
            <tbody>
              @for (role of roles; track role) {
                <tr>
                  <th scope="row" class="permission-role">{{ role }}</th>
                  <td>{{ permissions[role] }}</td>
                  @for (module of modules; track module) {
                    <td
                      [class.permission-yes]="allowed(role, module)"
                      [class.permission-no]="!allowed(role, module)"
                    >
                      {{ allowed(role, module) ? 'Allowed' : '—' }}
                    </td>
                  }
                </tr>
              }
            </tbody>
          </table>
        </div>
      </section>
      <p class="module-muted">
        Every signed-in role can manage its own subscription and password. General users can create
        and view tickets only after a Manager links their existing User account to a customer.
      </p>
    </main></app-workspace-nav
  >`,
})
export class PermissionsPage {
  readonly roles = fixedRoles;
  readonly permissions = rolePermissions;
  readonly modules = [
    'Users',
    'Customers',
    'Tickets',
    'Payments & reports',
    'Billing admin',
    'Permissions',
  ];
  allowed(role: FixedRole, module: string): boolean {
    return (
      role === 'Super Admin' ||
      (role === 'Admin' && module === 'Users') ||
      (role === 'Manager' && module === 'Customers') ||
      (role === 'Support' && module === 'Tickets') ||
      (role === 'Accountant' && module === 'Payments & reports') ||
      (role === 'User' && module === 'Tickets')
    );
  }
}
