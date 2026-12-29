# Subscription and Pricing - Technical Design

Status: Subscription foundation implemented and tested; local database deployment pending. Live payments and later operational phases remain gated.
Date: 2026-12-09
Scope: Individual user subscriptions in the existing Angular application and .NET APIs with SQL Server.

## 1. Confirmed requirements

- Individual account ownership, not organizations or team seats.
- Plans: Free, Basic, Professional, Business and Enterprise.
- Paid cycles: monthly (1 calendar month), quarterly (3 calendar months), yearly (12 calendar months).
- Professional trial: 7 days, with or without a payment method.
- Immediate paid upgrades using prorated payment.
- User-initiated upgrades and downgrades.
- Coupon/discount support.
- Administrator add/update/activate/deactivate controls for the catalogue and coupons.
- Connected-device counts are an initial entitlement candidate.
- Support payments initiated using UPI apps such as PhonePe and Paytm through an eligible gateway; do not assume these payments use wallet balance.
- Preserve existing Admin/User authorization. A subscription purchase must never grant administrative access.

Implementation of the foundation was requested after this design. This does not authorize live charges, provision a merchant account or select final prices. The full design below remains a roadmap: not every proposed table or phase is part of the initial delivery.

### Initial implementation boundary

- Billing is hosted in **Core API** under `/api/billing/*` and `/api/admin/billing/*`, layered controller → service (`Application.Core.Services`) → repository (`Application.Core.Repositories`), with contracts in `Application.Core.Models`. The database is shared and unchanged, so session-limit updates stay in one transaction. Angular's proxy routes these prefixes to Core.
- Initial customer pages: `/subscription`; administrator catalogue, prices, coupons and subscription listing: `/admin/subscriptions`.
- The first entitlement is **concurrent sign-in sessions**, reusing `Users.MaxActiveSessions`. This is not a physical-device registration or hardware identification feature.
- No made-up paid seed prices. Administrator-approved INR cycle prices can be entered and versioned.
- Checkout, card/UPI recurring authorization, gateway webhooks, live payment activation, invoices/refunds, coupon redemption and automated provider renewal are **not enabled** by this foundation. Trial with automatic renewal stays explicitly unavailable. No paid plan may be activated merely from an estimate.
- Upgrade quotes are persisted estimates; tax is explicitly unconfigured. Coupons can be managed/validated without consuming redemption capacity on preview.
- Trial and scheduled-change time boundaries must be enforced server-side. Production billing-worker/provider orchestration remains a later gated phase.
- The remaining tables, browser-device registration, arbitrary feature enforcement and roadmap milestones below are target design, not claims that those features already exist.

### Local rollout and validation

- Back up and verify the existing Identity database before schema rollout. Apply missing migrations 001-009 in order, then `Application.Core\Application.Core.Repositories\Database\010_Billing.sql`; do not recreate or overwrite existing user data. Migration 010 is idempotent and is executed twice by the integration fixtures.
- The current local database has **not** been migrated by this implementation. Restart the Identity debugging session after migration: Visual Studio reports ENC0046, so changes are not applied to its currently running process.
- Backend validation passed all 155 tests (28 billing tests), including concurrent trial claims, expiry/login/refresh enforcement, optimistic conflicts, immutable quotes and coupons. Browser/unit tests validate the Angular UI separately; they do not prove the unmigrated running API is ready.
- Seeds publish the five tier identities without approved paid prices. Initial configurable concurrent-session limits are Free 1, Basic 1, Professional 2, Business 5 and Enterprise 10; these are provisional defaults, not approved commercial commitments. Professional offers a once-per-account 7-day no-card trial.
- Metadata edits append drafts; publish explicitly. Existing subscriber snapshots and historical prices remain unchanged. `version` is an optimistic catalogue revision, not the internal entitlement version. New versions need explicit cycle prices.
- Unpaid scheduled paid changes never grant paid access: at expiry they fall back to Free. Provider-linked changes remain rejected until provider orchestration exists. Over-limit expiry revokes affected sessions and advances credential version.

## 2. Decisions still required

| Decision | Proposed default | State |
|---|---|---|
| Merchant country and legal entity | Confirm before gateway onboarding | Pending |
| Initial currency | INR if merchant/customer requirements permit | Proposed |
| First payment gateway | Razorpay sandbox for an eligible India-based merchant | Proposed; live eligibility unconfirmed |
| Actual plan prices | Configured by administrator, not invented seed charges | Pending |
| Device/session and other feature limits | Suggested matrix below | Pending approval |
| Trial reuse | Once per account across both modes | Proposed |
| Downgrade timing | Next paid period boundary | Proposed |
| Billing-cycle change timing | Next renewal; immediate same-cycle upgrades in release 1 | Proposed |
| Failed-renewal grace | Configurable, final duration not selected | Pending |
| Tax/invoice requirements | Merchant jurisdiction and accountant/provider review | Pending |
| Coupon stacking | One coupon per invoice, no stacking | Proposed |
| Audit and billing retention | Explicit deployment policy | Pending |

Do not make these assumptions silently configurable production behaviour without product approval.

## 3. Concepts and invariants

### Plan, price and trial

A plan describes the product tier. A version freezes its entitlements and trial policy. A price describes a currency and billing interval for that version. A trial is a subscription state, not another plan or billing interval.

Free subscriptions have no recurring price. Trial subscriptions reference the Professional plan version and may reference an intended paid conversion price. A recurring payment authorization is separate from the subscription.

### Core invariants

1. At most one current subscription exists per user; historical subscriptions remain available.
2. Trial claims are recorded separately and cannot be reset by cancelling or changing plans.
3. Access derives from server-side subscription state, time boundaries and entitlements, never an Angular-only flag or unverified checkout callback.
4. Published plan versions, accepted prices and issued invoices are not rewritten in place.
5. A deactivated plan/price blocks new checkout; it does not immediately revoke existing paid access.
6. Financial records and audit history are not hard-deleted by ordinary administration.
7. Upgrade entitlements change only after verified settlement, or a separately audited zero-payable change.
8. Browser identifiers, IP addresses and User-Agent estimates are not proof of physical device identity.
9. Repeated client requests and provider events cannot produce duplicate charges or apply a change twice.
10. Amounts, coupon eligibility, taxes and payment targets are calculated and validated by the backend.

## 4. Architecture and ownership

Use a cohesive billing module rather than adding payment concerns to authentication controllers.

- Angular: pricing catalogue, comparison, trial checkout, quotes, My Subscription, connected devices, invoices and administrator tools.
- Identity API: remains the source of truth for users, login, refresh sessions, roles and session revocation.
- Billing module: catalogue, subscriptions, entitlements, quotes, discounts, invoices, provider orchestration and lifecycle jobs. Initially this can live in the existing Core API with explicit services/repositories and `billing` SQL schema; a separate microservice is not required.
- Core API: enforces paid-feature policies and usage limits on protected operations in addition to existing account authorization.
- SQL Server: initial tables can share the user database so real foreign keys and transactions are possible. Separate-database ownership would require replacing cross-database FKs with validated references and reliable integration events.
- Payment gateway: hosted checkout, payment-method/mandate authorization, payment processing, settlement and signed webhooks.
- Background worker: trial expiry, scheduled changes, renewal reconciliation, reservation expiry, notifications and retry processing.

Do not build overlapping renewal schedulers. Decide whether gateway-managed subscriptions or application-managed recurring collections own the renewal schedule for each integration. Reconcile local state against the provider.

Current Angular proxy sends `/api/**` to Identity and `/core/**` to Core API. Billing routes hosted by Core must use the `/core/` mapping (or an explicitly revised proxy contract); do not introduce ambiguous `/api/billing` routing.

## 5. Lifecycle behaviour

### Free and trials

- Signup provisions Free access idempotently; backfill existing users before enforcing paid features.
- Starting a trial is explicit and transactional, inserting the trial claim and current subscription state together.
- `TrialEndsAt = TrialStartedAt + 7 days` in server UTC.
- No-payment-method trial: expiry transitions to Free; no automatic deduction.
- Authorized-payment-method trial: record selected conversion price, provider authorization and explicit recurring consent. Convert only on verified payment under the approved provider flow.
- Adding a payment method mid-trial does not restart or extend the trial.
- Cancelling auto-conversion preserves access until the original trial end.
- Failed trial conversion does not create paid entitlement. Exact retry/grace policy must be approved.
- Once per account is not once per person; duplicate-account abuse needs a separate policy.

### Paid access and cancellation

Paid service periods are half-open intervals `[PeriodStart, PeriodEnd)`. Paid intervals use calendar months, not hardcoded 30/90/365-day durations. Define month-end behaviour consistently, including leap years, and display the customer's local time without changing stored UTC timestamps.

Cancellation normally disables renewal while retaining access to the already-paid period end. Account deactivation blocks login but does not automatically cancel an external mandate: billing cancellation/reconciliation must be an explicit workflow.

Lifecycle jobs materialize transitions, but request-time entitlement checks also enforce expiry. A stopped worker must not leave expired paid access enabled indefinitely.

### Downgrades and limits

Schedule downgrades for the next renewal. Show effective time, new price and any over-limit resources. Never delete user data automatically to fit a smaller plan. Define read-only/create-blocked behaviour for over-limit resources. Require device/session selection or an explicitly communicated deterministic policy before effective downgrade; do not leave limits unenforced or silently select arbitrary devices.

## 6. Prorated immediate upgrades

Release 1: immediate upgrades within the same currency and billing interval, keeping the existing renewal boundary. Billing-cycle changes are scheduled for next renewal unless a separate immediate-switch policy is approved.

For the remaining fraction of the current service period:

- `RemainingFraction = RemainingDuration / CurrentPeriodDuration`.
- `OldCredit = EligibleNetPaidServiceAmount * RemainingFraction`.
- `NewCharge = TargetServiceAmountForSamePeriod * RemainingFraction`.
- `ProrationSubtotal = NewCharge - OldCredit`.

Illustration only: old monthly price 300, new monthly price 900, half the period remaining -> 150 unused credit, 450 new service cost, 300 subtotal payable before applicable coupon/tax adjustments.

Use actual period boundaries and currency minor-unit rounding rules; do not use binary floating-point or round each intermediate step arbitrarily. Preserve separate credit/debit invoice lines and the pricing inputs used for the quote. Credit only eligible amounts actually paid, with correct discount/tax treatment. Free/trial time and unpaid invoices do not generate paid-service credit. A negative result needs the approved credit-balance/refund policy; never issue an arbitrary automatic cash refund.

Flow:

1. Create a short-lived server quote, scoped to user and current subscription revision.
2. Show old credit, new service charge, discount, tax, final amount and next renewal date.
3. Confirm using an idempotency key and validate quote expiry, ownership, subscription revision and provider compatibility.
4. Create a provider payment for the exact quoted currency/amount; old entitlements remain active while payment is pending.
5. Verify provider signature/event and authoritative payment state.
6. Apply subscription change, invoice payment state and durable domain event transactionally.
7. If payment settles after quote expiry or another change won the race, reconcile explicitly; do not grant the wrong entitlement or lose a captured payment. Route to the agreed credit/refund/manual-review workflow.

A one-time prorated payment does not automatically update the recurring mandate. Some UPI/NACH flows require replacement authorization or a new subscription. Provider-specific capability checks must gate checkout.

## 7. Payments: UPI apps, wallets and cards

- Prefer hosted checkout; do not separately integrate every UPI app initially.
- PhonePe/Paytm/Google Pay are UPI app choices, not a guarantee of wallet funding.
- Mobile may use supported UPI intent; desktop may use provider QR/checkout flows.
- One-time UPI payment covers the purchased period only. Automatic renewals require a supported UPI AutoPay mandate or other recurring authorization.
- Card registration alone is not consent for automatic recurring debits.
- With-payment-method trial can use a supported recurring card or UPI mandate; any authorization/verification charge must be clearly disclosed by checkout.
- Wallet support is optional and dependent on gateway/merchant eligibility. Do not promise wallet recurring billing.
- Never collect/store card numbers, CVV, UPI PINs, raw mandates, access secrets or payment credentials in application logs/tables.
- Merchant KYC, product enablement and applicable recurring-payment rules must be verified before going live.

Provider pricing is time-sensitive and is not an application subscription charge. Gateway and recurring-billing fees, taxes and eligibility must be reconfirmed at onboarding. Official references:

- https://razorpay.com/pricing/
- https://razorpay.com/docs/payments/subscriptions
- https://razorpay.com/docs/payments/recurring-payments/upi/faqs
- https://stripe.com/in/pricing
- https://docs.stripe.com/india-accept-international-payments

## 8. Proposed entitlements

These limits are suggestions, not approved commercial commitments or prices.

| Entitlement | Free | Basic | Professional | Business | Enterprise |
|---|---:|---:|---:|---:|---:|
| Connected browsers/devices | 1 | 2 | 5 | 10 | Custom |
| Concurrent sessions | 1 | 1 | 2 | 5 | Custom |
| Own activity history visibility (days) | 7 | 30 | 90 | 180 | Custom |
| Export own reports | No | CSV | CSV/PDF | CSV/PDF + scheduled | Custom |
| Scheduled reports | 0 | 0 | 2 | 10 | Custom |
| Saved views | 2 | 5 | 20 | 50 | Custom |
| Support | Standard | Standard | Priority | Priority | Contract |

Professional trial uses Professional limits. Do not advertise reports/scheduling/exports as functional until those features are implemented. Business/Enterprise remain single-account packages in this scope; team seats and company SSO require a later organization model.

Security basics such as password changes, MFA when implemented, session revocation and security notifications should not be paywalled. Own-activity visibility does not grant access to the global administrator log. Audit retention and user-visible history limits are different policies.

## 9. SQL Server schema conventions

- Schema: `billing`; existing `dbo.Users` remains authoritative.
- IDs: `uniqueidentifier`, generated consistently by the application.
- Money: `decimal(19,4)`, nonnegative where appropriate; currency `char(3)` with supported-code validation.
- Timestamps: `datetimeoffset(7)` in UTC.
- Editable entities: CreatedAt/UpdatedAt, CreatedBy/UpdatedBy and SQL `rowversion`.
- Explicit FKs with restricted deletes for subscription/financial history.
- State values validated using CHECK constraints or lookup tables, not unrestricted strings.
- Unique provider references are scoped by provider and provider account/environment; nullable external IDs use filtered unique indexes.
- Keep test/live provider identities separate. A test event must never activate a live purchase.

### 9.1 Catalogue

#### billing.Plans

`Id PK, Code nvarchar(50) UNIQUE, Name nvarchar(100), Description nvarchar(1000), TierOrder int, IsFree bit, IsActive bit, IsPublic bit, SortOrder int`, audit fields, RowVersion.

Code is immutable after publication. TierOrder is presentation/upgrade guidance, not authorization. Ensure exactly one designated default Free plan through controlled configuration/validation.

#### billing.PlanVersions

`Id PK, PlanId FK, VersionNumber int, Status nvarchar(20), TrialDays int, PublishedAt nullable`, audit fields, RowVersion.

Unique `(PlanId, VersionNumber)`; trial days nonnegative; status Draft/Published/Retired. Published entitlement sets are immutable. Retired means unavailable for new purchase, not deletion of existing agreements.

#### billing.PlanPrices

`Id PK, PlanVersionId FK, BillingIntervalMonths int, Currency char(3), Amount decimal(19,4), IsActive bit, Provider nullable, ProviderPriceId nullable`, audit fields, RowVersion.

Intervals restricted to 1/3/12. Positive amounts for paid prices. Do not create a recurring zero-price row for Free. Allow historical prices, with at most one active offered price per `(PlanVersionId, BillingIntervalMonths, Currency)` for the initial single-provider offering. Enforce price/version consistency when attached to a subscription.

#### billing.Features

`Id PK, Code nvarchar(100) UNIQUE, Name nvarchar(150), ValueType nvarchar(20), Unit nullable, IsActive bit`.

ValueType Boolean/Integer. Feature codes are stable backend contracts; activation alone cannot invent executable functionality.

#### billing.PlanFeatures

`PlanVersionId FK, FeatureId FK, IsEnabled bit, LimitValue bigint nullable, IsUnlimited bit`.

Composite PK `(PlanVersionId, FeatureId)`; nonnegative numeric limits. Validate Boolean versus Integer shape and disallow contradictory unlimited/disabled/limit combinations.

### 9.2 Subscriptions and trials

#### billing.Subscriptions

`Id PK, UserId FK dbo.Users, PlanVersionId FK, PlanPriceId nullable FK, Status nvarchar(20), IsCurrent bit, StartedAt, TrialStartedAt nullable, TrialEndsAt nullable, TrialConversionPriceId nullable FK, CurrentPeriodStart nullable, CurrentPeriodEnd nullable, GraceEndsAt nullable, CancelAtPeriodEnd bit, AutoRenew bit, CancelledAt nullable, CancellationReason nullable, Provider nullable, ProviderSubscriptionId nullable, PaymentAuthorizationId nullable FK`, audit fields, RowVersion.

Status Free/Trialing/Active/PastDue/Expired/Cancelled. Filtered UNIQUE `(UserId) WHERE IsCurrent = 1`. Chronological checks on trial/service windows. Free/trial/paid state-specific required fields validated before commit. Subscription purchase and intended conversion prices must match their plan version/currency policies.

#### billing.TrialClaims

`Id PK, UserId FK UNIQUE, SubscriptionId FK, PlanVersionId FK, Mode nvarchar(30), ClaimedAt, EndsAt`.

Modes NoPaymentMethod/AuthorizedPaymentMethod. Once-per-account claim is durable; failed payment authorization must not consume a trial before the trial start transaction succeeds. Updating authorization mode does not insert a second claim or extend EndsAt.

#### billing.SubscriptionChanges

`Id PK, SubscriptionId FK, FromPlanVersionId FK, ToPlanVersionId nullable FK, FromPlanPriceId nullable FK, ToPlanPriceId nullable FK, ChangeType, RequestedBy FK, RequestedAt, EffectiveAt, Status, QuoteId nullable FK, InvoiceId nullable FK, Reason nullable, IdempotencyKey nvarchar(100)`.

Types Upgrade/Downgrade/CycleChange/Cancellation. States PendingPayment/Scheduled/Applied/Failed/Cancelled. Unique client-operation key scoped to account/operation. Prevent conflicting pending changes using transactional guards and a defined pending-change replacement policy.

#### billing.SubscriptionQuotes

`Id PK, UserId FK, SubscriptionId FK, SubscriptionRevision binary(8), TargetPlanPriceId FK, Currency, UnusedCredit, NewServiceAmount, DiscountAmount, TaxAmount, TotalAmount, CalculationVersion, CreatedAt, ExpiresAt, Status, InvoiceId nullable FK`.

Persist itemized quote inputs/lines needed to reproduce the calculation, including applied coupon and period boundaries. States Open/Accepted/Expired/Consumed/Cancelled. Never trust a client-submitted total. Use appropriate signed amounts for credit lines, not ambiguous negative payment totals.

### 9.3 Coupons

#### billing.Coupons

`Id PK, Code, NormalizedCode UNIQUE, DiscountType, DiscountValue, Currency nullable, MaximumDiscountAmount nullable, MinimumSubtotal nullable, StartsAt, EndsAt nullable, MaxRedemptions nullable, MaxPerUser, DurationType, DurationCycles nullable, NewCustomersOnly bit, IsActive bit`, audit fields, RowVersion.

Percentage: >0 and <=100. FixedAmount: >0 with matching currency. Define the currency for monetary caps/minimums too; reject unsupported cross-currency eligibility. Duration Once/Repeating/Forever, with a positive cycle count only for Repeating. Repeating means eligible billing cycles, not raw webhook count. No coupon stacking initially.

#### billing.CouponScopes

`Id PK, CouponId FK, PlanId FK, BillingIntervalMonths nullable`.

Validate allowed intervals and unique scope combinations. Define no-scope semantics explicitly (proposed: all otherwise eligible paid plans). Server validates target plan, currency and period for every quote/renewal.

#### billing.SubscriptionDiscounts

`Id PK, SubscriptionId FK, CouponId FK, SourceRedemptionId FK, EffectiveAt, EndsAt nullable, RemainingCycles nullable, Status`, immutable agreed discount snapshot.

Records recurring discount entitlement separately from individual checkout redemptions. Deactivating a coupon stops new claims, not existing promised recurring discounts. Policy changes require an explicit audited change rather than modifying old invoices.

#### billing.CouponRedemptions

`Id PK, CouponId FK, UserId FK, SubscriptionId FK, InvoiceId nullable FK, QuoteId nullable FK, Status, ReservedAt, ReservationExpiresAt, AppliedAt nullable, DiscountAmount, Currency`.

States Reserved/Applied/Released. Reserve capacity transactionally across simultaneous requests; applied and unexpired reserved uses count against the relevant cap. Expire/release abandoned checkout reservations idempotently. Uniquely bind redemption to checkout/invoice so retries cannot consume another use. Define how claims versus recurring invoice applications count toward MaxRedemptions (proposed: subscription claims count once; recurring usage belongs to SubscriptionDiscounts).

### 9.4 Billing, payment and integration records

#### billing.BillingCustomers

`Id PK, UserId FK, Provider, ProviderAccountKey, Environment, ProviderCustomerId, CreatedAt`.

Unique local mapping and unique external customer identity within provider/account/environment. Store only necessary customer information; never use card details as identity.

#### billing.PaymentAuthorizations

`Id PK, BillingCustomerId FK, ProviderAuthorizationId, MethodType, Status, AuthorizedAt nullable, RevokedAt nullable, ConsentAt, TermsVersion, MaximumAmount nullable, Currency nullable, NextDebitAt nullable`, RowVersion.

MethodType CardRecurring/UpiAutoPay/OtherSupported. Provider reference and mandate status only. Consent is explicit; authorization amount/verification charges are disclosed. Revocation and provider expiration are reconciled locally.

#### billing.Invoices

`Id PK, InvoiceNumber UNIQUE, UserId FK, SubscriptionId FK, Status, Currency, Subtotal, DiscountAmount, TaxAmount, TotalAmount, IssuedAt nullable, DueAt nullable, PaidAt nullable, BillingPeriodStart, BillingPeriodEnd`, invoice-time customer/legal/tax snapshots.

States Draft/Open/Paid/Void/Uncollectible. Issued invoices are immutable financial evidence; corrections use a defined credit-note/void/reissue policy under applicable law. Aggregate totals reconcile with invoice lines. A zero-payable invoice is a deliberate validated settlement path, not a fake successful gateway payment.

#### billing.InvoiceLines

`Id PK, InvoiceId FK, Description, PlanPriceId nullable FK, Quantity, UnitAmount, Subtotal, DiscountAmount, TaxAmount, TotalAmount, PeriodStart nullable, PeriodEnd nullable`, pricing/tax snapshots.

Explicit line kind Service/ProrationCredit/ProrationCharge/Adjustment. Define signed-line and tax rounding conventions once. Store final currency minor-unit amounts consistently when communicating with the provider.

#### billing.PaymentAttempts

`Id PK, InvoiceId FK, Provider, ProviderAccountKey, Environment, ProviderOrderId nullable, ProviderPaymentId nullable, IdempotencyKey, Status, Amount, Currency, FailureCode nullable, CreatedAt, CompletedAt nullable`.

States Pending/Succeeded/Failed/Cancelled. Multiple attempts may exist for one invoice; successful settlement is deduplicated and serialized. Validate invoice ownership, currency and captured amount; an authorization-only status is not automatically paid. Unique external IDs and scoped idempotency keys.

#### billing.WebhookEvents

`Id PK, Provider, ProviderAccountKey, Environment, ProviderEventId, EventType, ReceivedAt, ProcessedAt nullable, Status, RetryCount, SafeErrorCode nullable`, minimal validated routing references.

Unique provider/account/environment/event ID. Verify signature on raw request bytes before accepting the event. Do not log request bodies or secrets. If retaining provider payloads is necessary for reliable retries, encrypt and minimize them with a defined retention period. Persist durable work before acknowledging accepted events. Process retries and out-of-order events against current authoritative state.

#### billing.SubscriptionEvents

`Id PK, SubscriptionId FK, ActorId nullable FK, ActorType, EventType, OccurredAt, CorrelationId, SafeDetails`.

ActorType User/Admin/System/Provider. Events include TrialStarted/TrialExpired/UpgradeRequested/PaymentSucceeded/PlanChanged/DowngradeScheduled/RenewalFailed/CouponApplied/SubscriptionCancelled/AdminOverride. No secrets or raw payment payloads. Feed safe user-linked events into existing activity reporting through an explicit adapter/event mapping, not by giving users access to global administrator audit data.

#### billing.OutboxMessages

`Id PK, EventType, AggregateId, SafePayload, OccurredAt, ProcessedAt nullable, RetryCount, LastErrorCode nullable`.

Persist notifications/provider follow-up work with the originating domain transaction. Workers retry idempotently; provider API calls are not part of SQL transactions. Add reconciliation for external success/local failure cases.

Refunds, chargebacks and credit notes require durable records and access-reversal policies before production launch. They are a later schema detail, not covered by marking PaymentAttempts as failed after settlement.

### 9.5 Device/session enforcement

#### dbo.UserDevices

`Id PK, UserId FK, BrowserRegistrationHash, DisplayName, DeviceType nullable, Browser nullable, OperatingSystem nullable, FirstSeenAt, LastSeenAt, RevokedAt nullable`, RowVersion.

Use a random high-entropy browser registration secret with secure first-party storage; hash the server-side lookup secret. Use HttpOnly/Secure cookie transport where appropriate to deployment; never persist JWT/refresh tokens in browser localStorage for this feature. Registration is not a hardware fingerprint or authentication factor. Clearing storage or using another browser creates another installation. Record/communicate this limitation and a recovery flow.

#### Existing dbo.RefreshSessions additions

`DeviceId nullable FK, CreatedAt nullable, LastSeenAt nullable, RevocationReason nullable`.

Reuse existing ExpiresAt/RevokedAt and session family IDs. Decide migration/re-authentication handling for legacy sessions with no DeviceId before enforcing caps. Serialize device/session admission per account; rate-limit recovery/re-registration. Revoking a device revokes associated sessions and access per existing token-version/account validation mechanisms, without accidentally revoking unrelated users.

Connected-device count and concurrent-session count are separate concepts. Define countable sessions as non-revoked, non-expired session families; do not count refresh-token rotations as new sessions. IP is not a device identifier. LastSeen updates should be throttled rather than writing on every request.

Usage-based limits beyond devices require durable usage counters/reservations tied to real application operations, with atomic admission and a documented reset timezone/window.

## 10. API surface (proposed)

Logical routes below are Core API routes; Angular calls them through the `/core` proxy. Final route names must follow project conventions.

Public/customer:

- `GET /billing/plans` - published offers only.
- `GET /billing/me` - own subscription, renewal/trial state and entitlements.
- `POST /billing/trial` - start eligible trial idempotently.
- `POST /billing/quotes` - preview target plan/cycle/coupon.
- `POST /billing/checkouts` - accept valid quote and create checkout.
- `POST /billing/cancellation` - cancel renewal.
- `GET /billing/invoices` - own invoices only.
- `POST /billing/payment-authorizations` - provider-hosted authorization setup.
- `POST /billing/webhooks/{provider}` - signature-authorized provider callback; not a user JWT endpoint.

Identity-owned device routes:

- `GET /api/auth/devices` - own installations and sessions.
- `POST /api/auth/devices/{id}/revoke` - ownership checked, explicit confirmation.

Administrator:

- `/admin/billing/plans`, `/versions`, `/prices`, `/features` - controlled draft/publish/activation operations.
- `/admin/billing/coupons` and `/redemptions`.
- `/admin/billing/subscriptions` and explicit change/cancel/override operations.
- `/admin/billing/invoices`, `/payments`, `/events` - scoped financial visibility and audit.

Every user-owned resource checks ownership server-side. Admin checks use current authoritative roles, not just client visibility or stale JWT plan claims. Write requests carry optimistic concurrency where applicable; stale updates return explicit conflicts. Do not expose a generic admin SQL-like status-edit endpoint.

## 11. UI roadmap

Administrator menu:

- Subscription Management > Plans, Plan Versions, Prices, Features & Limits.
- User Subscriptions > details, trial grant, quote/change, scheduled downgrade, cancel renewal.
- Coupons > CRUD/activation and redemption history.
- Invoices & Payments > read/detail and controlled operations.
- Subscription Activity > business-event timeline.

Customer area:

- Pricing comparison with monthly/quarterly/yearly totals and clearly labelled equivalents.
- My Subscription with trial expiry, renewal amount/date and cancellation status.
- Upgrade quote breakdown, coupon eligibility/error and hosted checkout.
- Scheduled downgrade preview and over-limit warnings.
- Connected browsers/devices and session revocation.
- Own billing history and downloadable invoices when implemented.

Use existing native popup patterns, green branding, consistent fonts and global 12px button labels. Provide loading/error states, keyboard navigation and mobile layouts. Never display sandbox payment as a real paid purchase. Show total payable and renewal consent before redirecting to checkout.

## 12. Administration and operational controls

- Draft plans can be edited; published agreements require a new version/price.
- Activation/deactivation is auditable and distinguishes new-sale availability from existing service entitlement.
- Admin subscription overrides require a reason and clear notification; define whether an override changes billing, entitlement or both.
- Trial grants respect the default reuse policy; exceptional grants need an explicit audited override permission.
- Secrets belong in secure runtime configuration, never Angular bundles, source control or activity tables.
- Use HTTPS, minimum provider permissions, webhook signature verification, rate limiting and explicit retry monitoring.
- Retention, invoice legal requirements, tax rounding, refunds, disputes and dunning must be reviewed before production.
- Monitor paid-but-not-activated payments, duplicate provider events, retry backlogs, orphan reservations and entitlement discrepancies.

## 13. Migration and rollout

1. Inspect actual applied database migrations; select the next unused migration number (do not assume 008/009 availability).
2. Take and verify the required backup according to the existing database workflow.
3. Add idempotent billing schema migrations with FKs, checks, indexes and repeat-run tests.
4. Seed stable plan/feature codes. Keep unapproved paid prices unpublished/unavailable.
5. Assign existing users Free idempotently without changing roles or losing authentication/session history.
6. Deploy API compatibility before enabling customer UI or enforcement.
7. Validate sandbox end-to-end flows and activate features gradually behind explicit configuration.
8. Configure merchant-approved live credentials/webhooks separately; no sandbox-to-live record reuse.
9. Enable live checkout only after prices, taxes, policies, notifications and support/refund workflows are approved.

## 14. Delivery phases and acceptance criteria

### Phase 1 - Foundation and catalogue

Tables, migrations, immutable published versions, admin catalogue/feature/price screens and default Free assignment. Acceptance: repeatable migrations, roles unchanged, unpublished offers cannot be purchased, stale writes conflict.

### Phase 2 - Entitlements, trials and devices

Server enforcement, both trial modes' local lifecycle, trial claims, secure browser registration, session caps and device recovery. Provider-backed authorized-trial mode stays unavailable until phase 4 authorization exists. Acceptance: exact 7-day boundary, no second trial, concurrent device admissions cannot exceed caps, token rotation does not consume another slot.

### Phase 3 - Quotes, coupons and subscription UI

Proration calculator, immutable quotes, atomic coupon reservations, recurring discount agreement records, My Subscription and downgrade scheduling. Acceptance: amounts reproducible to currency precision, no client-price tampering, concurrent coupon limits preserved, quote expiry/conflicts explicit.

### Phase 4 - Gateway sandbox and billing

Hosted checkout, provider authorization, invoices, attempts, signed webhooks, idempotency, outbox/reconciliation and paid activation. Acceptance: both supported UPI/card flows tested, no activation from forged callbacks, duplicate/out-of-order events safe, captured-but-not-applied payments recoverable.

### Phase 5 - Renewals and operational readiness

Gateway-aligned renewal schedule, trial conversion, dunning/grace, expiry/downgrade jobs, cancellation, refunds/disputes design completion, notifications and admin reporting. Acceptance: job outages cannot extend access incorrectly, cancellation honours paid periods, mandate revocations reconciled.

### Phase 6 - Production gate

Merchant approval, final prices/limits, legal/tax/consent review, backup/rollback strategy, retention, support and monitored live smoke tests. Live activation requires explicit approval.

## 15. Test matrix

- Anonymous/general/admin authorization and cross-user ownership violations.
- Free backfill, one-current-subscription uniqueness and transactional competing changes.
- Trial start/end at exact UTC boundaries; leap/month-end paid periods.
- Trial with/without authorization, mid-trial method addition and cancellation.
- Same-cycle proration with discounted source, zero-payable target, unpaid invoice and rounding cases.
- Quote replay, expiry, altered price/currency/user and stale subscription version.
- Coupon validity boundaries, caps, fixed-currency mismatch, no stacking and concurrent final redemption.
- Payment failures, retries, duplicate settlement, tampered signatures, environment mismatch and out-of-order webhooks.
- Provider success with local persistence failure; outbox retry and reconciliation recovery.
- Concurrent device logins, legacy sessions, browser re-registration, revocation and downgrade over-limit cases.
- UI loading/error/cancel paths, 12px buttons, mobile layouts and no API writes on cancelled popups.

## 16. Explicit non-goals for the first implementation

- Physical device identification/MAC addresses, exact IP geolocation or invasive fingerprinting.
- Organizations, team seats, company directory/SSO and organization billing.
- Multiple payment gateways enabled simultaneously before one is proven end to end.
- Custom tax engine, metered API billing or features that do not yet exist in the product.
- Live payment enablement without confirmed merchant eligibility, commercial values and approval.
