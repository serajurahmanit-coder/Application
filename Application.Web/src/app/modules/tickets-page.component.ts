import { DatePipe } from '@angular/common';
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
import { AuthService } from '../auth/auth.service';
import { apiError } from '../auth/api-error';
import { ToastService } from '../shared/toast.service';
import { WorkspaceNav } from './workspace-nav.component';
interface Ticket {
  id: string;
  customerId: string;
  subject: string;
  description: string;
  status: string;
  resolution: string | null;
  createdAt: string;
}
@Component({
  selector: 'app-tickets-page',
  imports: [WorkspaceNav, ReactiveFormsModule, DatePipe],
  styleUrl: './modules.css',
  template: ` <app-workspace-nav title="Tickets"
    ><main class="module-shell">
      <div class="module-heading">
        <div>
          <span class="eyebrow">{{ handler() ? 'SUPPORT OPERATIONS' : 'YOUR SUPPORT' }}</span>
          <h1>Tickets</h1>
          <p>
            {{
              handler()
                ? 'Review customer requests, track progress and record resolutions.'
                : 'Create and track support requests for your linked customer account.'
            }}
          </p>
        </div>
        @if (auth.hasRole('Super Admin', 'User')) {
          <button
            class="button button-primary"
            (click)="create()"
            [disabled]="loading() || saving()"
          >
            Create ticket
          </button>
        }
      </div>
      <div class="module-tools">
        <div class="field">
          <label for="ticket-search">Search tickets</label
          ><input
            id="ticket-search"
            [formControl]="search"
            placeholder="Subject, description or resolution"
          />
        </div>
        <div class="field">
          <label for="ticket-filter">Status</label
          ><select id="ticket-filter" [formControl]="filter">
            <option value="">All statuses</option>
            <option>Open</option>
            <option value="InProgress">In Progress</option>
            <option>Resolved</option>
          </select>
        </div>
        <button class="button button-outline" (click)="load()" [disabled]="loading() || saving()">
          Refresh
        </button>
      </div>
      @if (error()) {
        <div class="notice notice-error" role="alert">{{ error() }}</div>
      }
      <section class="data-panel" aria-label="Support tickets">
        <div class="table-scroll" [attr.aria-busy]="loading()">
          <table class="module-table">
            <thead>
              <tr>
                <th>Request</th>
                <th>Status</th>
                <th>Created</th>
                <th>Customer</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              @for (ticket of visible(); track ticket.id) {
                <tr>
                  <td>
                    <strong>{{ ticket.subject }}</strong>
                    <p class="module-description">{{ ticket.description }}</p>
                    @if (ticket.resolution) {
                      <p class="module-description">
                        <strong>Resolution:</strong> {{ ticket.resolution }}
                      </p>
                    }
                  </td>
                  <td>
                    <span class="status-pill">{{
                      ticket.status === 'InProgress' ? 'In Progress' : ticket.status
                    }}</span>
                  </td>
                  <td>{{ ticket.createdAt | date: 'medium' }}</td>
                  <td>{{ ticket.customerId }}</td>
                  <td>
                    <button class="button button-outline" (click)="view(ticket)">
                      {{ handler() ? 'Handle ticket' : 'View ticket' }}
                    </button>
                  </td>
                </tr>
              } @empty {
                <tr>
                  <td colspan="5" class="empty-state" role="status">
                    {{
                      loading()
                        ? 'Loading tickets...'
                        : error()
                          ? 'Tickets could not be loaded. Use Refresh to retry.'
                          : 'No matching tickets.'
                    }}
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <div class="module-pager">
          <span>{{ filtered().length }} tickets · Page {{ page() }}</span>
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
      @if (!handler()) {
        <p class="permission-note">
          A Manager must link your existing User account to a customer before you can create
          tickets. Only your customer's tickets are returned by the API.
        </p>
      }
      <dialog
        #editor
        class="module-dialog"
        aria-labelledby="ticket-editor-title"
        (cancel)="close($event)"
      >
        <h2 id="ticket-editor-title">{{ selected()?.subject || 'Create ticket' }}</h2>
        @if (selected(); as ticket) {
          <p class="module-description">{{ ticket.description }}</p>
          <p class="module-muted">
            Customer {{ ticket.customerId }} · {{ ticket.createdAt | date: 'medium' }}
          </p>
        }
        <form [formGroup]="form" (ngSubmit)="save()">
          @if (!selected()) {
            @if (auth.isSuperAdmin()) {
              <div class="field">
                <label for="ticket-customer">Customer</label
                ><select id="ticket-customer" formControlName="customerId">
                  <option value="">Select customer</option>
                  @for (customer of customers(); track customer.id) {
                    <option [value]="customer.id">
                      {{ customer.name }} · {{ customer.contact }}
                    </option>
                  }
                </select>
              </div>
            }
            <div class="field">
              <label for="ticket-subject">Subject</label
              ><input id="ticket-subject" formControlName="subject" maxlength="200" />
            </div>
            <div class="field">
              <label for="ticket-description">Description</label
              ><textarea
                id="ticket-description"
                formControlName="description"
                maxlength="4000"
              ></textarea>
            </div>
          } @else if (handler()) {
            <div class="field">
              <label for="ticket-status">Status</label
              ><select id="ticket-status" formControlName="status">
                <option>Open</option>
                <option value="InProgress">In Progress</option>
                <option>Resolved</option>
              </select>
            </div>
            <div class="field">
              <label for="ticket-resolution">Resolution / support notes</label
              ><textarea
                id="ticket-resolution"
                formControlName="resolution"
                maxlength="4000"
              ></textarea
              ><span class="field-hint">A resolution is required to resolve a ticket.</span>
            </div>
          } @else {
            <p><strong>Status:</strong> {{ selected()?.status }}</p>
            <p class="module-description">
              <strong>Resolution:</strong>
              {{ selected()?.resolution || 'Pending support response' }}
            </p>
          }
          @if (validation()) {
            <p class="module-error" role="alert">{{ validation() }}</p>
          }
          <div class="module-footer">
            <button
              type="button"
              class="button button-outline"
              (click)="close()"
              [disabled]="saving()"
            >
              Close
            </button>
            @if (!selected() || handler()) {
              <button class="button button-primary" type="submit" [disabled]="saving()">
                {{ saving() ? 'Saving...' : selected() ? 'Save ticket' : 'Submit ticket' }}
              </button>
            }
          </div>
        </form>
      </dialog>
    </main></app-workspace-nav
  >`,
})
export class TicketsPage {
  readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  readonly handler = computed(() => this.auth.hasRole('Super Admin', 'Support'));
  readonly customers = signal<{ id: string; name: string; contact: string }[]>([]);
  readonly tickets = signal<Ticket[]>([]);
  readonly loading = signal(false);
  readonly saving = signal(false);
  readonly error = signal('');
  readonly validation = signal('');
  readonly selected = signal<Ticket | null>(null);
  readonly page = signal(1);
  readonly search = new FormControl('', { nonNullable: true });
  readonly filter = new FormControl('', { nonNullable: true });
  private readonly term = signal('');
  private readonly status = signal('');
  readonly filtered = computed(() =>
    this.tickets().filter(
      (t) =>
        (!this.status() || t.status === this.status()) &&
        [t.subject, t.description, t.resolution].join(' ').toLowerCase().includes(this.term()),
    ),
  );
  readonly visible = computed(() =>
    this.filtered().slice((this.page() - 1) * 20, this.page() * 20),
  );
  readonly form = new FormGroup({
    customerId: new FormControl('', { nonNullable: true }),
    subject: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.maxLength(200)],
    }),
    description: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.maxLength(4000)],
    }),
    status: new FormControl('Open', { nonNullable: true }),
    resolution: new FormControl('', {
      nonNullable: true,
      validators: [Validators.maxLength(4000)],
    }),
  });
  @ViewChild('editor') private editor!: ElementRef<HTMLDialogElement>;
  constructor() {
    this.search.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((v) => {
      this.term.set(v.trim().toLowerCase());
      this.page.set(1);
    });
    this.filter.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((v) => {
      this.status.set(v);
      this.page.set(1);
    });
    this.load();
  }
  load(): void {
    if (this.loading() || this.saving()) return;
    if (this.auth.isSuperAdmin()) {
      this.http
        .get<{ id: string; name: string; contact: string }[]>('/api/customers')
        .pipe(takeUntilDestroyed(this.destroyRef))
        .subscribe({
          next: (items) => this.customers.set(items),
          error: (error: unknown) => this.toast.error(apiError(error)),
        });
    }
    this.loading.set(true);
    this.error.set('');
    this.http
      .get<Ticket[]>('/api/tickets')
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: (items) => {
          this.tickets.set(items);
          this.page.set(1);
        },
        error: (e: unknown) => this.error.set(apiError(e)),
      });
  }
  create(): void {
    if (!this.auth.hasRole('Super Admin', 'User') || this.saving()) return;
    this.selected.set(null);
    this.validation.set('');
    this.form.reset({
      customerId: '',
      subject: '',
      description: '',
      status: 'Open',
      resolution: '',
    });
    this.editor.nativeElement.showModal();
  }
  view(ticket: Ticket): void {
    if (this.saving()) return;
    this.selected.set(ticket);
    this.validation.set('');
    this.form.reset({
      subject: ticket.subject,
      description: ticket.description,
      status: ticket.status,
      resolution: ticket.resolution ?? '',
    });
    this.editor.nativeElement.showModal();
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
    const t = this.selected();
    if (t && !this.handler()) return;
    const v = this.form.getRawValue();
    if (!t && this.auth.isSuperAdmin() && !v.customerId) {
      this.validation.set('Select a customer for this ticket.');
      return;
    }
    if (
      !t &&
      (this.form.controls.subject.invalid ||
        this.form.controls.description.invalid ||
        !v.subject.trim() ||
        !v.description.trim())
    ) {
      this.validation.set(
        'A subject and description are required (maximum 200 and 4000 characters).',
      );
      return;
    }
    if (
      t &&
      (this.form.controls.resolution.invalid || (v.status === 'Resolved' && !v.resolution.trim()))
    ) {
      this.validation.set(
        'Enter a resolution before marking this ticket Resolved (maximum 4000 characters).',
      );
      return;
    }
    this.validation.set('');
    const operation = t
      ? this.http.put('/api/tickets/' + t.id, {
          status: v.status,
          resolution: v.resolution.trim() || null,
        })
      : this.http.post('/api/tickets', {
          subject: v.subject.trim(),
          description: v.description.trim(),
          ...(this.auth.isSuperAdmin() ? { customerId: v.customerId } : {}),
        });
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
          this.toast.success(t ? 'Ticket updated.' : 'Ticket created.');
          this.load();
        },
        error: (e: unknown) => this.toast.error(apiError(e)),
      });
  }
}
