import { CurrencyPipe, DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { finalize, forkJoin } from 'rxjs';
import { apiError } from '../auth/api-error';
import { BillingSubscriptionSummary } from '../billing/billing.models';
import { WorkspaceNav } from './workspace-nav.component';
interface Payment {
  id: string;
  userId: string;
  orderId: string;
  paymentId: string;
  amount: number;
  currency: string;
  status: string;
  createdAt: string;
}
@Component({
  selector: 'app-payments-page',
  imports: [WorkspaceNav, CurrencyPipe, DatePipe, ReactiveFormsModule],
  styleUrl: './modules.css',
  template: ` <app-workspace-nav title="Payments &amp; reports"
    ><main class="module-shell">
      <div class="module-heading">
        <div>
          <span class="eyebrow">FINANCE OPERATIONS</span>
          <h1>Payments &amp; reports</h1>
          <p>
            Verified payment records and subscription reporting, without billing administration
            access.
          </p>
        </div>
        <button class="button button-outline" (click)="load()" [disabled]="loading()">
          Refresh reports
        </button>
      </div>
      @if (error()) {
        <div class="notice notice-error" role="alert">
          {{ error() }} Reports may be out of date.
        </div>
      }
      <div class="module-metrics">
        <article class="metric-card">
          <div class="metric-label">PAYMENT RECORDS</div>
          <h3>{{ payments().length }}</h3>
          <p>Provider-verified transaction history</p>
        </article>
        <article class="metric-card">
          <div class="metric-label">SUBSCRIPTIONS ON PAGE</div>
          <h3>{{ subscriptions().length }}</h3>
          <p>Report page {{ reportPage() }}</p>
        </article>
        <article class="metric-card">
          <div class="metric-label">ACTIVE / TRIAL ON PAGE</div>
          <h3>{{ active() }}</h3>
          <p>Active and trialing subscriptions</p>
        </article>
      </div>
      <div class="module-tools">
        <div class="field">
          <label for="payment-search">Search payments</label
          ><input
            id="payment-search"
            [formControl]="search"
            placeholder="User, order, payment ID or status"
          />
        </div>
        <button
          class="button button-outline"
          (click)="exportPayments()"
          [disabled]="loading() || !filtered().length"
        >
          Export payment CSV
        </button>
      </div>
      <section class="data-panel" aria-label="Payment records">
        <div class="section-heading module-panel">
          <div>
            <h2>Payment history</h2>
            <p>
              Payments are recorded by server-side gateway verification, never manually marked
              successful.
            </p>
          </div>
        </div>
        <div class="table-scroll" [attr.aria-busy]="loading()">
          <table class="module-table">
            <thead>
              <tr>
                <th>User account</th>
                <th>Amount</th>
                <th>Status</th>
                <th>Order / payment reference</th>
                <th>Created</th>
              </tr>
            </thead>
            <tbody>
              @for (payment of visible(); track payment.id) {
                <tr>
                  <td>{{ payment.userId }}</td>
                  <td>{{ payment.amount | currency: payment.currency }}</td>
                  <td>
                    <span class="status-pill">{{ payment.status }}</span>
                  </td>
                  <td>{{ payment.orderId }}<br />{{ payment.paymentId }}</td>
                  <td>{{ payment.createdAt | date: 'medium' }}</td>
                </tr>
              } @empty {
                <tr>
                  <td colspan="5" class="empty-state" role="status">
                    {{
                      loading()
                        ? 'Loading payments...'
                        : error()
                          ? 'Payments could not be loaded. Use Refresh reports to retry.'
                          : 'No matching payments.'
                    }}
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <div class="module-pager">
          <span>{{ filtered().length }} payments · Page {{ paymentPage() }}</span>
          <div>
            <button
              class="button button-outline"
              (click)="paymentPage.set(paymentPage() - 1)"
              [disabled]="paymentPage() === 1"
            >
              Previous payments</button
            ><button
              class="button button-outline"
              (click)="paymentPage.set(paymentPage() + 1)"
              [disabled]="paymentPage() * 20 >= filtered().length"
            >
              Next payments
            </button>
          </div>
        </div>
      </section>
      <section class="data-panel module-panel" aria-label="Subscription report">
        <div class="section-heading">
          <div>
            <h2>Subscription report</h2>
            <p>Current plan, status and access expiry for each account.</p>
          </div>
        </div>
        <div class="table-scroll" [attr.aria-busy]="loading()">
          <table class="module-table">
            <thead>
              <tr>
                <th>Account</th>
                <th>Plan</th>
                <th>Status</th>
                <th>Trial ends</th>
                <th>Paid period ends</th>
              </tr>
            </thead>
            <tbody>
              @for (subscription of subscriptions(); track subscription.userId) {
                <tr>
                  <td>
                    <strong>{{ subscription.displayName }}</strong><br />{{ subscription.userId }}
                  </td>
                  <td>{{ subscription.planName }}</td>
                  <td>{{ subscription.status }}</td>
                  <td>{{ (subscription.trialEndsAt | date: 'medium') || '—' }}</td>
                  <td>{{ (subscription.currentPeriodEnd | date: 'medium') || '—' }}</td>
                </tr>
              } @empty {
                <tr>
                  <td colspan="5" class="empty-state" role="status">
                    {{
                      loading()
                        ? 'Loading report...'
                        : error()
                          ? 'Report could not be loaded. Use Refresh reports to retry.'
                          : 'No subscriptions on this page.'
                    }}
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <div class="module-pager">
          <span>Page {{ reportPage() }} · Up to 50 accounts per page</span>
          <div>
            <button
              class="button button-outline"
              (click)="load(reportPage() - 1)"
              [disabled]="loading() || reportPage() === 1"
            >
              Previous report</button
            ><button
              class="button button-outline"
              (click)="load(reportPage() + 1)"
              [disabled]="loading() || subscriptions().length < 50"
            >
              Next report
            </button>
          </div>
        </div>
      </section>
    </main></app-workspace-nav
  >`,
})
export class PaymentsPage {
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  readonly payments = signal<Payment[]>([]);
  readonly subscriptions = signal<BillingSubscriptionSummary[]>([]);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly reportPage = signal(1);
  readonly paymentPage = signal(1);
  readonly search = new FormControl('', { nonNullable: true });
  private readonly term = signal('');
  readonly filtered = computed(() =>
    this.payments().filter((p) =>
      [p.userId, p.orderId, p.paymentId, p.status].join(' ').toLowerCase().includes(this.term()),
    ),
  );
  readonly visible = computed(() =>
    this.filtered().slice((this.paymentPage() - 1) * 20, this.paymentPage() * 20),
  );
  readonly active = computed(
    () =>
      this.subscriptions().filter((s) => s.status === 'Active' || s.status === 'Trialing').length,
  );
  constructor() {
    this.search.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((v) => {
      this.term.set(v.trim().toLowerCase());
      this.paymentPage.set(1);
    });
    this.load();
  }
  load(page = this.reportPage()): void {
    if (this.loading() || page < 1) return;
    this.loading.set(true);
    this.error.set('');
    forkJoin({
      payments: this.http.get<Payment[]>('/api/payments'),
      subscriptions: this.http.get<BillingSubscriptionSummary[]>('/api/reports/subscriptions', {
        params: { page, pageSize: 50 },
      }),
    })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: ({ payments, subscriptions }) => {
          this.payments.set(payments);
          this.subscriptions.set(subscriptions);
          this.reportPage.set(page);
          this.paymentPage.set(1);
        },
        error: (e: unknown) => this.error.set(apiError(e)),
      });
  }
  exportPayments(): void {
    const cell = (v: unknown) =>
      '"' +
      String(v ?? '')
        .replace(/^[=+@-]/, "'$&")
        .replace(/"/g, '""') +
      '"';
    const rows = [
      ['User account', 'Amount', 'Currency', 'Status', 'Order ID', 'Payment ID', 'Created'],
      ...this.filtered().map((p) => [
        p.userId,
        p.amount,
        p.currency,
        p.status,
        p.orderId,
        p.paymentId,
        p.createdAt,
      ]),
    ];
    const url = URL.createObjectURL(
      new Blob(['\uFEFF' + rows.map((r) => r.map(cell).join(',')).join('\r\n')], {
        type: 'text/csv;charset=utf-8',
      }),
    );
    const a = document.createElement('a');
    a.href = url;
    a.download = 'workspace-payments.csv';
    a.click();
    URL.revokeObjectURL(url);
  }
}
