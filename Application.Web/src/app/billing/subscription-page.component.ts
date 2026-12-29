import { CurrencyPipe, DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, DestroyRef, ElementRef, ViewChild, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Observable, finalize, firstValueFrom, forkJoin } from 'rxjs';
import { CheckoutOrder, CheckoutPayment, RazorpayCheckout } from './razorpay-checkout.service';
import { apiError } from '../auth/api-error';
import { AuthService } from '../auth/auth.service';
import { ToastService } from '../shared/toast.service';
import {
  BillingAccount,
  BillingCatalog,
  BillingPlan,
  BillingPrice,
  BillingQuote,
  billingCycle,
} from './billing.models';

@Component({
  selector: 'app-subscription-page',
  imports: [CurrencyPipe, DatePipe, ReactiveFormsModule, RouterLink],
  templateUrl: './subscription-page.component.html',
  styleUrl: './billing.css',
})
export class SubscriptionPage {
  readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly checkoutGateway = inject(RazorpayCheckout);
  private destroyed = false;
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  readonly account = signal<BillingAccount | null>(null);
  readonly catalog = signal<BillingCatalog | null>(null);
  readonly quote = signal<BillingQuote | null>(null);
  readonly pendingPayment = signal<CheckoutPayment | null>(null);
  readonly loading = signal(false);
  readonly saving = signal(false);
  readonly error = signal('');
  readonly action = signal<'trial' | 'cancel' | 'downgrade' | null>(null);
  readonly target = signal<BillingPlan | null>(null);
  readonly cycle = billingCycle;
  readonly coupon = new FormControl('', {
    nonNullable: true,
    validators: [Validators.maxLength(50)],
  });
  @ViewChild('confirmation') private confirmation!: ElementRef<HTMLDialogElement>;

  constructor() {
    this.load();
  }

  load(): void {
    if (this.loading() || this.saving()) return;
    this.quote.set(null);
    this.loading.set(true);
    this.error.set('');
    forkJoin({
      account: this.http.get<BillingAccount>('/api/billing/me'),
      catalog: this.http.get<BillingCatalog>('/api/billing/catalog'),
    })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: ({ account, catalog }) => {
          this.account.set(account);
          this.catalog.set(catalog);
        },
        error: (error: unknown) => this.error.set(apiError(error)),
      });
  }

  offeredPrices(plan: BillingPlan): BillingPrice[] {
    return plan.prices.filter((price) => price.isActive);
  }

  canDowngrade(plan: BillingPlan): boolean {
    const account = this.account();
    const current = this.catalog()?.plans.find((item) => item.id === account?.planId);
    return (
      !!account &&
      account.status === 'Active' &&
      !!account.currentPeriodEnd &&
      !!current &&
      plan.isActive &&
      plan.tierOrder < current.tierOrder
    );
  }

  confirm(action: 'trial' | 'cancel' | 'downgrade', plan: BillingPlan | null = null): void {
    if (this.loading() || this.saving()) return;
    this.error.set('');
    this.target.set(plan);
    this.action.set(action);
    this.confirmation.nativeElement.showModal();
  }

  close(event?: Event): void {
    event?.preventDefault();
    if (this.saving()) return;
    this.confirmation.nativeElement.close();
    this.action.set(null);
  }

  submit(): void {
    if (this.saving() || !this.action()) return;
    const action = this.action();
    let operation: Observable<BillingAccount>;
    if (action === 'trial')
      operation = this.http.post<BillingAccount>('/api/billing/trial', {
        withPaymentMethod: false,
      });
    else if (action === 'downgrade' && this.target())
      operation = this.http.post<BillingAccount>('/api/billing/downgrade', {
        planId: this.target()!.id,
      });
    else if (action === 'cancel')
      operation = this.http.post<BillingAccount>('/api/billing/cancel', {});
    else return;
    this.saving.set(true);
    this.error.set('');
    operation
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.saving.set(false)),
      )
      .subscribe({
        next: (account) => {
          this.account.set(account);
          this.quote.set(null);
          this.confirmation.nativeElement.close();
          this.action.set(null);
          this.toast.success(
            action === 'trial'
              ? 'Professional trial started. No payment method was added.'
              : action === 'cancel'
                ? 'Renewal cancellation saved.'
                : 'Downgrade scheduled.',
          );
        },
        error: (error: unknown) => this.toast.error(apiError(error)),
      });
  }

  preview(price: BillingPrice): void {
    if (this.loading() || this.saving()) return;
    this.coupon.markAsTouched();
    if (this.coupon.invalid) return;
    this.quote.set(null);
    this.error.set('');
    this.saving.set(true);
    this.http
      .post<BillingQuote>('/api/billing/quotes', {
        planPriceId: price.id,
        couponCode: this.coupon.value.trim() || null,
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.saving.set(false)),
      )
      .subscribe({
        next: (quote) => this.quote.set(quote),
        error: (error: unknown) => this.toast.error(apiError(error)),
      });
  }

  async checkout(): Promise<void> {
    const quote = this.quote();
    if (
      this.loading() ||
      this.saving() ||
      this.pendingPayment() ||
      !quote?.paymentAvailable ||
      !this.catalog()?.paymentsEnabled
    )
      return;
    if (Date.parse(quote.expiresAt) <= Date.now()) {
      this.toast.error('This quote expired. Preview the plan again.');
      this.quote.set(null);
      return;
    }
    this.saving.set(true);
    try {
      const order = await firstValueFrom(
        this.http
          .post<CheckoutOrder>('/api/billing/checkout/orders', { quoteId: quote.id })
          .pipe(takeUntilDestroyed(this.destroyRef)),
      );
      if (this.destroyed) return;
      const payment = await this.checkoutGateway.open(order);
      if (this.destroyed) return;
      this.pendingPayment.set(payment);
      await this.verifyPayment(payment);
    } catch (error: unknown) {
      if (!this.destroyed) this.toast.error(apiError(error));
    } finally {
      if (!this.destroyed) this.saving.set(false);
    }
  }

  async retryVerification(): Promise<void> {
    const payment = this.pendingPayment();
    if (!payment || this.loading() || this.saving()) return;
    this.saving.set(true);
    try {
      await this.verifyPayment(payment);
    } catch (error: unknown) {
      if (!this.destroyed) this.toast.error(apiError(error));
    } finally {
      if (!this.destroyed) this.saving.set(false);
    }
  }

  private async verifyPayment(payment: CheckoutPayment): Promise<void> {
    const account = await firstValueFrom(
      this.http
        .post<BillingAccount>('/api/billing/checkout/verify', payment)
        .pipe(takeUntilDestroyed(this.destroyRef)),
    );
    if (this.destroyed) return;
    this.account.set(account);
    this.quote.set(null);
    this.pendingPayment.set(null);
    this.toast.success('Test payment verified by the server. Subscription updated.');
  }

  clearQuote(): void {
    this.quote.set(null);
  }
}
