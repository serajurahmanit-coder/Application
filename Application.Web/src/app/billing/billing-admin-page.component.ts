import { CurrencyPipe, DatePipe } from '@angular/common';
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
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Observable, Subscription, finalize } from 'rxjs';
import { AdminNavigation } from '../pages/admin-navigation.component';
import { apiError } from '../auth/api-error';
import { ToastService } from '../shared/toast.service';
import { positionActionPopover } from '../shared/position-action-popover';
import {
  BillingCoupon,
  BillingPlan,
  BillingSubscriptionSummary,
  billingCycle,
} from './billing.models';

type Editor = 'plan' | 'price' | 'coupon' | 'activation' | 'publish';

@Component({
  selector: 'app-billing-admin-page',
  imports: [CurrencyPipe, DatePipe, RouterLink, ReactiveFormsModule, AdminNavigation],
  templateUrl: './billing-admin-page.component.html',
  styleUrls: ['./billing.css', '../shared/row-action-icons.css'],
})
export class BillingAdminPage {
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly toast = inject(ToastService);
  private readSubscription?: Subscription;
  readonly plans = signal<BillingPlan[]>([]);
  readonly coupons = signal<BillingCoupon[]>([]);
  readonly subscriptions = signal<BillingSubscriptionSummary[]>([]);
  readonly search = signal('');
  readonly openActions = signal<string | null>(null);
  readonly filteredPlans = computed(() => {
    const term = this.search().trim().toLowerCase();
    if (!term) return this.plans();
    return this.plans().filter((plan) =>
      [
        plan.name,
        plan.code,
        plan.description,
        plan.status,
        plan.isActive ? 'active' : 'inactive',
        plan.isPublic ? 'public' : 'hidden',
        ...plan.prices.map((price) => `${price.amount} ${price.currency}`),
      ]
        .join(' ')
        .toLowerCase()
        .includes(term),
    );
  });
  readonly filteredCoupons = computed(() => {
    const term = this.search().trim().toLowerCase();
    if (!term) return this.coupons();
    return this.coupons().filter((coupon) =>
      [
        coupon.code,
        coupon.discountType,
        String(coupon.value),
        coupon.currency ?? '',
        coupon.isActive ? 'active' : 'inactive',
      ]
        .join(' ')
        .toLowerCase()
        .includes(term),
    );
  });
  readonly subscriptionPage = signal(1);
  readonly subscriptionPageSize = 50;
  readonly tab = signal<'plans' | 'coupons' | 'subscriptions'>('plans');
  readonly loading = signal(false);
  readonly saving = signal(false);
  readonly error = signal('');
  readonly saveError = signal('');
  readonly message = signal('');
  readonly editor = signal<Editor | null>(null);
  readonly selectedPlan = signal<BillingPlan | null>(null);
  readonly selectedCoupon = signal<BillingCoupon | null>(null);
  readonly cycle = billingCycle;
  readonly form = new FormGroup({
    code: new FormControl('', { nonNullable: true }),
    name: new FormControl('', { nonNullable: true }),
    description: new FormControl('', { nonNullable: true }),
    tierOrder: new FormControl(1, { nonNullable: true }),
    trialDays: new FormControl(0, { nonNullable: true }),
    maxActiveSessions: new FormControl(1, { nonNullable: true }),
    isPublic: new FormControl(true, { nonNullable: true }),
    intervalMonths: new FormControl(1, { nonNullable: true }),
    amount: new FormControl<number | null>(null),
    discountType: new FormControl<'Percentage' | 'FixedAmount'>('Percentage', {
      nonNullable: true,
    }),
    value: new FormControl<number | null>(null),
    startsAt: new FormControl('', { nonNullable: true }),
    endsAt: new FormControl('', { nonNullable: true }),
    maxRedemptions: new FormControl<number | null>(null),
    maxPerUser: new FormControl(1, { nonNullable: true }),
  });
  @ViewChild('editorDialog') private dialog!: ElementRef<HTMLDialogElement>;
  private initialEditor: 'plan' | 'coupon' | null = null;

  constructor() {
    this.route.queryParamMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((params) => {
      this.readSubscription?.unsubscribe();
      this.loading.set(false);
      if (this.dialog?.nativeElement.open) {
        this.dialog.nativeElement.close();
        this.editor.set(null);
      }
      const section = params.get('section');
      this.tab.set(section === 'coupons' || section === 'subscriptions' ? section : 'plans');
      this.message.set('');
      this.search.set('');
      this.initialEditor =
        params.get('action') === 'add' && this.tab() !== 'subscriptions'
          ? this.tab() === 'coupons'
            ? 'coupon'
            : 'plan'
          : null;
      this.load();
    });
  }

  positionActions(event: MouseEvent, popover: HTMLElement): void {
    positionActionPopover(event, popover, 200);
  }

  actionsToggled(id: string, event: Event): void {
    const popover = event.target;
    if (!(popover instanceof HTMLElement)) return;
    if (popover.matches(':popover-open')) this.openActions.set(id);
    else if (this.openActions() === id) this.openActions.set(null);
  }

  navigateToUsers(section: 'activity' | 'users', create = false): void {
    void this.router.navigate(['/admin'], {
      queryParams: { section, ...(create ? { action: 'add' } : {}) },
    });
  }

  changeTab(tab: 'plans' | 'coupons' | 'subscriptions'): void {
    if (this.loading() || this.saving()) return;
    this.tab.set(tab);
    this.load();
  }

  load(page = this.subscriptionPage()): void {
    if (this.loading() || this.saving() || !Number.isInteger(page) || page < 1) return;
    this.loading.set(true);
    this.error.set('');
    if (this.tab() === 'plans')
      this.read(this.http.get<BillingPlan[]>('/api/admin/billing/plans'), (items) =>
        this.plans.set(items),
      );
    else if (this.tab() === 'coupons')
      this.read(this.http.get<BillingCoupon[]>('/api/admin/billing/coupons'), (items) =>
        this.coupons.set(items),
      );
    else
      this.read(
        this.http.get<BillingSubscriptionSummary[]>('/api/admin/billing/subscriptions', {
          params: { page, pageSize: this.subscriptionPageSize },
        }),
        (items) => {
          this.subscriptions.set(items);
          this.subscriptionPage.set(page);
        },
      );
  }

  private read<T>(request: Observable<T>, next: (items: T) => void): void {
    this.readSubscription = request
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: (items) => {
          next(items);
          if (this.initialEditor) {
            const editor = this.initialEditor;
            this.initialEditor = null;
            this.loading.set(false);
            this.open(editor);
          }
        },
        error: (error: unknown) => this.error.set(apiError(error)),
      });
  }

  private localDate(value: string): string {
    const date = new Date(value);
    const adjusted = new Date(date.getTime() - date.getTimezoneOffset() * 60000);
    return adjusted.toISOString().slice(0, 16);
  }

  open(mode: Editor, plan: BillingPlan | null = null, coupon: BillingCoupon | null = null): void {
    if (this.loading() || this.saving()) return;
    this.selectedPlan.set(plan);
    this.selectedCoupon.set(coupon);
    this.editor.set(mode);
    this.saveError.set('');
    this.form.reset({
      code: plan?.code ?? coupon?.code ?? '',
      name: plan?.name ?? '',
      description: plan?.description ?? '',
      tierOrder: plan?.tierOrder ?? 1,
      trialDays: plan?.trialDays ?? 0,
      maxActiveSessions: plan?.maxActiveSessions ?? 1,
      isPublic: plan?.isPublic ?? true,
      intervalMonths: 1,
      amount: null,
      discountType: coupon?.discountType ?? 'Percentage',
      value: coupon?.value ?? null,
      startsAt: this.localDate(coupon?.startsAt ?? new Date().toISOString()),
      endsAt: coupon?.endsAt ? this.localDate(coupon.endsAt) : '',
      maxRedemptions: coupon?.maxRedemptions ?? null,
      maxPerUser: coupon?.maxPerUser ?? 1,
    });
    for (const control of Object.values(this.form.controls)) {
      control.clearValidators();
      control.updateValueAndValidity({ emitEvent: false });
    }
    const controls = this.form.controls;
    if (mode === 'plan') {
      controls.code.setValidators([
        Validators.required,
        Validators.pattern(/^[A-Z][A-Z0-9_]{1,49}$/),
      ]);
      controls.name.setValidators([Validators.required, Validators.maxLength(100)]);
      controls.description.setValidators([Validators.maxLength(1000)]);
      controls.tierOrder.setValidators([
        Validators.required,
        Validators.min(0),
        Validators.max(10000),
        Validators.pattern(/^\d+$/),
      ]);
      controls.trialDays.setValidators([
        Validators.required,
        Validators.min(0),
        Validators.max(365),
        Validators.pattern(/^\d+$/),
      ]);
      controls.maxActiveSessions.setValidators([
        Validators.required,
        Validators.min(1),
        Validators.max(1000),
        Validators.pattern(/^\d+$/),
      ]);
    } else if (mode === 'price') {
      controls.amount.setValidators([
        Validators.required,
        Validators.min(0.01),
        Validators.max(10000000),
        Validators.pattern(/^\d+(\.\d{1,2})?$/),
      ]);
      controls.intervalMonths.setValidators([
        Validators.required,
        Validators.pattern(/^(1|3|12)$/),
      ]);
    } else if (mode === 'coupon') {
      controls.code.setValidators([
        Validators.required,
        Validators.maxLength(50),
        Validators.pattern(/^[A-Za-z0-9_-]+$/),
      ]);
      controls.value.setValidators([
        Validators.required,
        Validators.min(0.01),
        Validators.max(1000000000),
        Validators.pattern(/^\d+(\.\d{1,2})?$/),
      ]);
      controls.startsAt.setValidators([Validators.required]);
      controls.maxPerUser.setValidators([
        Validators.required,
        Validators.min(1),
        Validators.max(1000),
        Validators.pattern(/^\d+$/),
      ]);
      controls.maxRedemptions.setValidators([
        Validators.min(1),
        Validators.max(1000000000),
        Validators.pattern(/^\d+$/),
      ]);
    }
    for (const control of Object.values(controls))
      control.updateValueAndValidity({ emitEvent: false });
    this.dialog.nativeElement.showModal();
  }

  close(event?: Event): void {
    event?.preventDefault();
    if (this.saving()) return;
    this.dialog.nativeElement.close();
    this.editor.set(null);
    this.clearAddAction();
  }

  private clearAddAction(): boolean {
    if (!this.route.snapshot.queryParamMap.has('action')) return false;
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { action: null },
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
    return true;
  }

  save(): void {
    if (this.saving()) return;
    this.form.markAllAsTouched();
    if (this.form.invalid) {
      this.toast.warning(this.validationMessage());
      return;
    }
    const value = this.form.getRawValue();
    const plan = this.selectedPlan();
    const coupon = this.selectedCoupon();
    const mode = this.editor();
    let request: Observable<unknown>;
    if (mode === 'plan') {
      const body = {
        code: value.code.trim(),
        name: value.name.trim(),
        description: value.description.trim(),
        tierOrder: value.tierOrder,
        trialDays: value.trialDays,
        maxActiveSessions: value.maxActiveSessions,
        isPublic: value.isPublic,
        version: plan?.version,
      };
      request = plan
        ? this.http.put(`/api/admin/billing/plans/${plan.id}`, body)
        : this.http.post('/api/admin/billing/plans', body);
    } else if (mode === 'price' && plan) {
      request = this.http.post(`/api/admin/billing/plans/${plan.id}/prices`, {
        intervalMonths: Number(value.intervalMonths),
        currency: 'INR',
        amount: value.amount,
        version: plan.version,
      });
    } else if (mode === 'publish' && plan) {
      request = this.http.post(`/api/admin/billing/plans/${plan.id}/publish`, {
        version: plan.version,
      });
    } else if (mode === 'activation' && (plan || coupon)) {
      const selected = plan ?? coupon!;
      request = this.http.post(
        `/api/admin/billing/${plan ? 'plans' : 'coupons'}/${selected.id}/activation`,
        { isActive: !selected.isActive, version: selected.version },
      );
    } else if (mode === 'coupon') {
      if (value.maxRedemptions !== null && value.maxPerUser > value.maxRedemptions) {
        this.fail(
          'Maximum uses per user cannot exceed the overall redemption limit. Increase the overall limit or leave it blank.',
        );
        return;
      }
      if (value.discountType === 'Percentage' && (value.value ?? 0) > 100) {
        this.fail('Percentage must not exceed 100.');
        return;
      }
      if (
        !Number.isFinite(Date.parse(value.startsAt)) ||
        (value.endsAt &&
          (!Number.isFinite(Date.parse(value.endsAt)) ||
            Date.parse(value.endsAt) <= Date.parse(value.startsAt)))
      ) {
        this.fail('Enter valid dates; end must be after start.');
        return;
      }
      const body = {
        code: value.code.trim(),
        discountType: value.discountType,
        value: value.value,
        currency: value.discountType === 'FixedAmount' ? 'INR' : null,
        startsAt: new Date(value.startsAt).toISOString(),
        endsAt: value.endsAt ? new Date(value.endsAt).toISOString() : null,
        maxRedemptions: value.maxRedemptions,
        maxPerUser: value.maxPerUser,
        version: coupon?.version,
      };
      request = coupon
        ? this.http.put(`/api/admin/billing/coupons/${coupon.id}`, body)
        : this.http.post('/api/admin/billing/coupons', body);
    } else return;
    this.saving.set(true);
    this.saveError.set('');
    request
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.saving.set(false)),
      )
      .subscribe({
        next: () => {
          this.dialog.nativeElement.close();
          this.editor.set(null);
          this.message.set('');
          this.toast.success(
            mode === 'publish'
              ? 'Plan version published.'
              : plan || coupon
                ? 'Changes updated successfully.'
                : 'Saved successfully.',
          );
          this.saving.set(false);
          if (!this.clearAddAction()) this.load();
        },
        error: (error: unknown) => this.fail(apiError(error)),
      });
  }

  private fail(text: string): void {
    this.saveError.set('');
    this.toast.error(text);
  }

  private validationMessage(): string {
    const c = this.form.controls;
    const issues: [string, { errors: Record<string, unknown> | null }, string][] = [
      [
        'Plan code',
        c.code,
        'use uppercase letters, digits and underscore only, starting with a letter (e.g. PRO_PLAN); no spaces',
      ],
      ['Coupon code', c.code, 'use letters, digits, hyphen or underscore only; no spaces'],
      ['Plan name', c.name, 'enter a name up to 100 characters'],
      ['Description', c.description, 'keep it within 1000 characters'],
      ['Tier order', c.tierOrder, 'enter a whole number from 0 to 10000'],
      ['Concurrent session limit', c.maxActiveSessions, 'enter a whole number from 1 to 1000'],
      ['Trial days', c.trialDays, 'enter a whole number from 0 to 365'],
      ['Billing cycle', c.intervalMonths, 'choose monthly, quarterly or yearly'],
      ['Amount', c.amount, 'enter an amount greater than 0 with at most 2 decimals'],
      ['Discount value', c.value, 'enter a value greater than 0 with at most 2 decimals'],
      ['Starts at', c.startsAt, 'select a start date and time'],
      ['Maximum uses per user', c.maxPerUser, 'enter a whole number from 1 to 1000'],
      [
        'Overall redemption limit',
        c.maxRedemptions,
        'enter a whole number of at least 1 or leave it blank',
      ],
    ];
    const mode = this.editor();
    for (const [label, control, hint] of issues) {
      if (!control.errors) continue;
      const isCode = label === 'Plan code' || label === 'Coupon code';
      if (isCode && (label === 'Plan code') !== (mode === 'plan')) continue;
      return control.errors['required'] ? `${label} is required.` : `${label}: ${hint}.`;
    }
    return 'Check the highlighted fields before saving.';
  }
}
