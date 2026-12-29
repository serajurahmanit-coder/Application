export interface BillingPrice {
  id: string;
  intervalMonths: number;
  currency: string;
  amount: number;
  isActive: boolean;
}

export interface BillingPlan {
  id: string;
  code: string;
  name: string;
  description: string;
  tierOrder: number;
  isActive: boolean;
  isPublic: boolean;
  version: number;
  status?: string;
  trialDays: number;
  maxActiveSessions: number;
  prices: BillingPrice[];
}

export interface BillingCatalog {
  plans: BillingPlan[];
  paymentsEnabled: boolean;
  paymentMessage: string;
}

export interface BillingAccount {
  subscriptionId: string;
  planId: string;
  planCode: string;
  planName: string;
  status: string;
  trialEndsAt: string | null;
  currentPeriodStart: string | null;
  currentPeriodEnd: string | null;
  cancelAtPeriodEnd: boolean;
  maxActiveSessions: number;
  trialAvailable: boolean;
  scheduledPlanName: string | null;
  paymentsEnabled: boolean;
  paymentMessage: string;
}

export interface BillingQuote {
  id: string;
  planName: string;
  currency: string;
  creditAmount: number;
  chargeAmount: number;
  discountAmount: number;
  taxAmount: number | null;
  totalAmount: number;
  expiresAt: string;
  paymentAvailable: boolean;
  message: string;
}

export interface BillingCoupon {
  id: string;
  code: string;
  discountType: 'Percentage' | 'FixedAmount';
  value: number;
  currency: string | null;
  startsAt: string;
  endsAt: string | null;
  maxRedemptions: number | null;
  maxPerUser: number;
  isActive: boolean;
  version: number;
}

export interface BillingSubscriptionSummary {
  userId: string;
  displayName: string;
  planName: string;
  status: string;
  trialEndsAt: string | null;
  currentPeriodEnd: string | null;
}

export function billingCycle(months: number): string {
  return months === 1 ? 'Monthly' : months === 3 ? 'Quarterly' : 'Yearly';
}
