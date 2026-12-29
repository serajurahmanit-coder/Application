import { HttpClient } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  ElementRef,
  ViewChild,
  computed,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { finalize } from 'rxjs';
import { apiError } from '../auth/api-error';
import { ToastService } from '../shared/toast.service';
import { WorkspaceNav } from './workspace-nav.component';
interface Customer {
  id: string;
  name: string;
  contact: string;
  userId: string;
}
@Component({
  selector: 'app-customers-page',
  imports: [WorkspaceNav, ReactiveFormsModule],
  styleUrl: './modules.css',
  template: ` <app-workspace-nav title="Customers"
    ><main class="module-shell">
      <div class="module-heading">
        <div>
          <span class="eyebrow">CUSTOMER OPERATIONS</span>
          <h1>Customers</h1>
          <p>Manage customer contacts and link each customer to an existing User account.</p>
        </div>
        <button class="button button-primary" (click)="open()" [disabled]="loading() || saving()">
          Add customer
        </button>
      </div>
      <div class="module-tools">
        <div class="field">
          <label for="customer-search">Search customers</label
          ><input
            id="customer-search"
            [formControl]="search"
            placeholder="Name, contact or User account GUID"
          />
        </div>
        <button class="button button-outline" (click)="load()" [disabled]="loading() || saving()">
          Refresh
        </button>
      </div>
      @if (error()) {
        <div class="notice notice-error" role="alert">{{ error() }}</div>
      }
      <section class="data-panel" aria-label="Customer directory">
        <div class="table-scroll" [attr.aria-busy]="loading()">
          <table class="module-table">
            <thead>
              <tr>
                <th>Name</th>
                <th>Contact</th>
                <th>Linked User account GUID</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              @for (customer of visible(); track customer.id) {
                <tr>
                  <td>
                    <strong>{{ customer.name }}</strong>
                  </td>
                  <td>{{ customer.contact }}</td>
                  <td>{{ customer.userId }}</td>
                  <td>
                    <button
                      class="button button-outline"
                      [attr.aria-label]="'Edit ' + customer.name"
                      (click)="open(customer)"
                    >
                      Edit</button
                    ><button
                      class="button button-outline"
                      [attr.aria-label]="'Delete ' + customer.name"
                      (click)="remove(customer)"
                    >
                      Delete
                    </button>
                  </td>
                </tr>
              } @empty {
                <tr>
                  <td colspan="4" class="empty-state" role="status">
                    {{
                      loading()
                        ? 'Loading customers...'
                        : error()
                          ? 'Customers could not be loaded. Use Refresh to retry.'
                          : 'No matching customers.'
                    }}
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <div class="module-pager">
          <span>{{ filtered().length }} customers · Page {{ page() }}</span>
          <div>
            <button
              class="button button-outline"
              (click)="page.set(page() - 1)"
              [disabled]="page() === 1"
            >
              Previous</button
            ><button
              class="button button-outline"
              (click)="page.set(page() + 1)"
              [disabled]="page() * 20 >= filtered().length"
            >
              Next
            </button>
          </div>
        </div>
      </section>
      <dialog
        #editor
        class="module-dialog"
        aria-labelledby="customer-editor-title"
        (cancel)="close($event)"
      >
        <h2 id="customer-editor-title">
          {{ deleting() ? 'Delete customer' : selected() ? 'Edit customer' : 'Add customer' }}
        </h2>
        @if (deleting()) {
          <p>Delete {{ selected()?.name }}? Customers with existing tickets cannot be deleted.</p>
        } @else {
          <form id="customer-form" [formGroup]="form" (ngSubmit)="save()">
            <div class="field">
              <label for="customer-name">Name</label
              ><input id="customer-name" formControlName="name" maxlength="150" />
            </div>
            <div class="field">
              <label for="customer-contact">Contact</label
              ><input id="customer-contact" formControlName="contact" maxlength="200" />
            </div>
            <div class="field">
              <label for="customer-user">Existing User account GUID</label
              ><input
                id="customer-user"
                formControlName="userId"
                placeholder="00000000-0000-0000-0000-000000000000"
              /><span class="field-hint"
                >Use the account ID, not its email or login user ID. The API verifies the account
                has the User role.</span
              >
            </div>
            @if (form.touched && form.invalid) {
              <p class="module-error" role="alert">
                Name, contact and a valid User account GUID are required.
              </p>
            }
          </form>
        }
        <div class="module-footer">
          <button class="button button-outline" (click)="close()" [disabled]="saving()">
            Cancel</button
          ><button class="button button-primary" (click)="save()" [disabled]="saving()">
            {{ saving() ? 'Saving...' : deleting() ? 'Delete customer' : 'Save customer' }}
          </button>
        </div>
      </dialog>
    </main></app-workspace-nav
  >`,
})
export class CustomersPage {
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  readonly customers = signal<Customer[]>([]);
  readonly loading = signal(false);
  readonly saving = signal(false);
  readonly error = signal('');
  readonly selected = signal<Customer | null>(null);
  readonly deleting = signal(false);
  readonly page = signal(1);
  readonly search = new FormControl('', { nonNullable: true });
  private readonly term = signal('');
  readonly filtered = computed(() =>
    this.customers().filter((c) =>
      [c.name, c.contact, c.userId].join(' ').toLowerCase().includes(this.term()),
    ),
  );
  readonly visible = computed(() =>
    this.filtered().slice((this.page() - 1) * 20, this.page() * 20),
  );
  readonly form = new FormGroup({
    name: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.maxLength(150), Validators.pattern(/\S/)],
    }),
    contact: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.maxLength(200), Validators.pattern(/\S/)],
    }),
    userId: new FormControl('', {
      nonNullable: true,
      validators: [
        Validators.required,
        Validators.pattern(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i),
      ],
    }),
  });
  @ViewChild('editor') private editor!: ElementRef<HTMLDialogElement>;
  constructor() {
    this.search.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((v) => {
      this.term.set(v.trim().toLowerCase());
      this.page.set(1);
    });
    this.load();
  }
  load(): void {
    if (this.loading() || this.saving()) return;
    this.loading.set(true);
    this.error.set('');
    this.http
      .get<Customer[]>('/api/customers')
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: (items) => {
          this.customers.set(items);
          this.page.set(1);
        },
        error: (e: unknown) => this.error.set(apiError(e)),
      });
  }
  open(customer: Customer | null = null): void {
    if (this.loading() || this.saving()) return;
    this.selected.set(customer);
    this.deleting.set(false);
    this.form.reset({
      name: customer?.name ?? '',
      contact: customer?.contact ?? '',
      userId: customer?.userId ?? '',
    });
    this.editor.nativeElement.showModal();
  }
  remove(customer: Customer): void {
    this.open(customer);
    this.deleting.set(true);
  }
  close(event?: Event): void {
    if (this.saving()) {
      event?.preventDefault();
      return;
    }
    this.editor.nativeElement.close();
  }
  save(): void {
    if (this.saving()) return;
    this.form.markAllAsTouched();
    if (!this.deleting() && this.form.invalid) return;
    const c = this.selected();
    const v = this.form.getRawValue();
    const body = { name: v.name.trim(), contact: v.contact.trim(), userId: v.userId.trim() };
    const operation =
      this.deleting() && c
        ? this.http.delete('/api/customers/' + c.id)
        : c
          ? this.http.put('/api/customers/' + c.id, body)
          : this.http.post('/api/customers', body);
    this.saving.set(true);
    operation
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.saving.set(false)),
      )
      .subscribe({
        next: () => {
          this.saving.set(false);
          this.close();
          this.toast.success(this.deleting() ? 'Customer deleted.' : 'Customer saved.');
          this.load();
        },
        error: (e: unknown) => this.toast.error(apiError(e)),
      });
  }
}
