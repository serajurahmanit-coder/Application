# Application.Identity migrations and audit

Identity uses API → Services → Repositories, with shared contracts in Models. Identity scripts 001–009, 011 and the sample-user helper are in `Application.Identity\Application.Identity.Repositories\Database`; billing script 010 remains in Core.Repositories. Moving files does not change the database.

## Fixed roles and permissions

| Role | Permission |
|---|---|
| Super Admin | Full access |
| Admin | Manage users (not subscription administration) |
| Manager | Manage customers |
| Support | Handle tickets |
| Accountant | Payments & Reports |
| User | General user; own linked-customer tickets and subscription |

After a verified backup and migrations 001–010, apply `011_RolesAndPermissions.sql`. It creates the six roles and fixed permission mappings. On first application only, **all existing Admin accounts become Super Admin**, their token versions increment, and refresh sessions are revoked; sign in again. Later reruns do not upgrade newly created Admin accounts. No application database migration has been executed by this implementation. Do not rerun earlier role-consolidation migration 006 after introducing the new roles.

`GET /api/admin/roles` exposes the read-only catalog only to current Super Admin accounts. `/api/auth/me` includes current database roles and their fixed permission codes. Admin and Super Admin can manage users; only Super Admin can assign or modify a Super Admin account. The last eligible account of either administrative role cannot be deactivated, demoted or made verification-pending. Managers, Support, Accountants and Users cannot use Identity user administration. Core independently enforces module access; hiding UI navigation is not the authorization boundary.

Apply `Application.Identity.Repositories\Database\007_UserNames.sql` after migrations 001–006 before running the updated API. It adds nullable `nvarchar(100)` name columns, is safe to rerun, and does not infer or backfill existing names or change login IDs. Back up the database first and verify the target connection. For the current HTTPS Development launch profile, the connection targets local SQL Server LocalDB `ApplicationIdentity` with Windows integrated authentication. From the solution directory, the equivalent command is:

```powershell
sqlcmd -S '(localdb)\MSSQLLocalDB' -d ApplicationIdentity -E -b -i Application.Identity\Application.Identity.Repositories\Database\007_UserNames.sql
```

This command is only appropriate for that local integrated-auth target. If launch environment variables, user secrets, environment variables, or configuration override the connection, use the actual effective target and its appropriate authentication instead; do not put credentials in command history. Restart the Identity API after deployment or migration.

Apply `Application.Identity.Repositories\Database\008_ActivityConnectionMetadata.sql` after 007 and before deploying this version. Back up and verify the actual target first; the migration is idempotent and adds nullable columns without backfilling existing activity. For the same verified local Development target, run:

```powershell
sqlcmd -S '(localdb)\MSSQLLocalDB' -d ApplicationIdentity -E -b -i Application.Identity\Application.Identity.Repositories\Database\008_ActivityConnectionMetadata.sql
```

Apply `Application.Identity.Repositories\Database\009_DeviceLimit.sql` after 008. It is idempotent and adds `Users.MaxActiveSessions` (default 1, must be at least 1), the maximum concurrent non-revoked, non-expired refresh-session families, not a physical-device count. The limit applies only to users in the `User` role; administrators are never limited. A login while the limit is reached returns `409` with `code: "alreadyLoggedIn"`. A session counts as active until it is logged out, revoked, or reaches its refresh expiry. Subscription plans can later set `MaxActiveSessions` per user.

```powershell
sqlcmd -I -S '(localdb)\MSSQLLocalDB' -d ApplicationIdentity -E -b -i Application.Identity\Application.Identity.Repositories\Database\009_DeviceLimit.sql
```

On `409` with `code: "alreadyLoggedIn"`, the login UI opens a confirmation dialog. **Cancel** (or Escape) only closes it. **Stay login** resubmits the same credentials to `POST /api/auth/login` with `replaceExistingSessions: true` (default false). Credentials and account eligibility are checked again. In one transaction, replacement increments `TokenVersion`, revokes all previous refresh sessions, creates the new session, and records `SessionsReplaced` and `LoginSucceeded`. Failed or stale requests do not revoke sessions. Other users are unaffected. No additional database migration is needed.

Identity checks the account/token version on authenticated requests. Core also validates each authenticated controller request through Identity's `/api/auth/me`, after local JWT validation, with no positive-result cache. Configure Core's `IdentityApi:BaseUrl` (or `IdentityApi__BaseUrl`) to the trusted HTTPS Identity address; locally it is `https://localhost:7141`. TLS validation stays enabled and redirects are not followed. Old tokens are rejected on the next request after replacement commits, including before JWT expiry; already-running requests are not interrupted. Core requires Identity availability: rejection returns 401, and validation outages/timeouts return 503 with server logging. The old browser returns to login on its next protected request, not by a server-pushed navigation.

## API contract

`POST /api/auth/signup` accepts `email`, `mobileNumber`, `password`, `confirmPassword`, `firstName`, optional `middleName`, and `lastName`. A successful signup response includes generated `userId` in addition to the existing verification fields. The administrator's `POST /api/admin/users` accepts its existing `{ user, temporaryPassword }` envelope; `user` now contains `firstName`, optional `middleName`, `lastName`, `email`, `mobileNumber`, `role`, `isActive`, and optional `revision`. `PUT /api/admin/users/{id}` accepts the same user fields. Neither accepts a client-selected login ID; unknown `userId` properties cannot change it. Admin create returns `userId` (the account GUID), `loginUserId` (the generated login ID), and `message`.

Names are trimmed and Unicode NFC-normalized, up to 100 UTF-16 code units each. First and last are required; blank middle names become null. Each nonempty name starts and ends with a Unicode letter or combining mark, contains at least one letter, and may otherwise contain letters, combining marks, ASCII spaces, straight or curly apostrophes, and hyphens. Invalid requests receive validation errors. The API returns nullable name fields in `GET /api/auth/me` and admin user listings, alongside the immutable `userId`; admin audit actor/target names use stored names when available and fall back to the original login ID. Existing accounts may have null names until updated. Login continues to accept either the existing user ID or email.

### Administrator user directory

`GET /api/admin/users` accepts a separate directory query:

- `page`: 1–100000, default 1; `pageSize`: 1–100, default 20.
- Optional `search`: at most 200 UTF-16 code units. Empty means all users; nonempty text is a literal, case-insensitive substring (not trimmed). SQL wildcard characters `%`, `_`, `[`, and backslash are escaped, not interpreted as patterns.
- `sortBy`: exactly `name`, `contact`, `role`, `status`, or `verification`, default `name`.
- `sortDirection`: exactly `asc` or `desc`, default `asc`. Invalid values, including empty sort values, return HTTP 400 validation errors.

Search covers immutable login `userId`, each name and the full display name, email/mobile, role labels (including the `General user` alias for `User`), and the displayed status and verification labels. Missing fields also match `No email`, `No mobile number`, and `No name`; missing roles match `No role`. Actions and hidden account fields are not searched or sorted.

Status precedence is `Disabled`, `Locked` (lockout strictly after the controller's single TimeProvider UTC timestamp), `Verification pending`, then `Active`. Verification precedence is `Admin-managed (contact unverified unless shown verified)`, `Mobile test only`/`Mobile test pending`, `Email verified`, `Email pending`, then `Legacy account`. Managed accounts do not inherit pending public-signup verification labels.

Sorting occurs across all matched accounts before pagination: name is the full display name with legacy login-ID fallback; contact orders by email (or `No email`), then mobile (or `No mobile number`); other keys use displayed labels. Comparisons are case-insensitive, with account `Id` ascending as the stable final tie-breaker in either direction. `totalCount` is the matched count, including on empty/out-of-range pages. The response shape and administrator authorization are unchanged. `/api/admin/activity` also accepts an optional `userId` account GUID: it returns events where that user is the actor or target, with matching filtered counts and chronological ordering. Access remains Admin-only. Authentication events (login success, available-account incorrect-password attempts, refresh and logout) are now recorded for all roles; earlier unrecorded general-user events cannot be reconstructed.


### Connection metadata in administrator activity

The Admin-only activity response adds nullable trailing fields `deviceType`, `browser`, `operatingSystem`, `ipAddress`, `applicationHost`, `location`, `sessionId`, `outcome`, `reason`, and `correlationId`. Existing rows and calls without an HTTP context have null connection fields. New login, incorrect-password, refresh, logout, administrator request, and successful management events capture available request metadata; events remain written with their original transaction. Unrecognized or unlinked attempts are not newly recorded. Outcomes are Success for recorded statuses below 400 and Failure otherwise; the known incorrect-password reason is `IncorrectPassword`, otherwise reason is null. A session ID is the refresh-family GUID for successful login, refresh and logout, not a token. Other events have no session reference.

Device, browser, and OS are coarse best-effort classifications of the client-supplied User-Agent, which can be absent, misleading, or spoofed; they do not prove a device identity. No browser ID, MAC address, device fingerprint, or token is collected. The host is only the request Host hostname, bounded to 253 characters, and is also client-supplied; paths and queries are not included. IP is only the server-observed remote connection address (normalized when IPv4-mapped), never the raw X-Forwarded-For header. Behind a proxy it can therefore be the proxy address; no broad proxy trust is enabled. Location is only `Local/private` for loopback, RFC1918, link-local, and IPv6 unique-local addresses, or `Unavailable`; no geolocation service is used. Correlation is the bounded server HttpContext trace identifier, not a client correlation header. Apply appropriate access, retention, and privacy controls to the IP and activity records.

## Persistent billing foundation (migration 010)

Apply `Application.Core\Application.Core.Repositories\Database\010_Billing.sql` **after 001–009 and before deploying these binaries**. Authentication now depends on the billing schema. Migration 010 does not modify migration 008 or its unrelated metadata scope. Verify the effective target, take a backup, and verify that backup using the established deployment workflow before applying it. **No live/local application database was migrated by this implementation**; only disposable, uniquely named integration-test databases were created. The migration remains pending for the application database. For the previously verified LocalDB target, and only after independently verifying its backup:

```powershell
sqlcmd -I -S '(localdb)\MSSQLLocalDB' -d ApplicationIdentity -E -b -i Application.Core\Application.Core.Repositories\Database\010_Billing.sql
```

The SQL fixture copies 010 into test output and executes every migration, including 010, twice. Tests use `APPLICATION_IDENTITY_TEST_SQL`, or LocalDB by default, with a new disposable database per fixture. They never migrate the configured application database.

### Placement and implemented scope

Billing now lives in **Application.CoreAPI** (controller → service → repository): `Application.Core\Application.CoreAPI\Controllers\BillingControllers.cs`, class libraries `Application.Core.Services`, `Application.Core.Repositories` and `Application.Core.Models`. The database is unchanged and shared; Core needs `ConnectionStrings:CoreDatabase` (set in its launchSettings). Core writes the same transaction to `dbo.Users.MaxActiveSessions`, so entitlement/session changes remain atomic. Identity keeps only users/roles and still calls the shared `BillingLifecycle` on sign-in/refresh. Core's Admin policy asks Identity `/api/auth/me` for current roles. The agreed routes are `/api/billing` and `/api/admin/billing`. All require authentication; administrator routes use the existing authoritative `Admin` policy, not role/plan claims supplied by a browser. Owner IDs come exclusively from `sub`. Billing errors use ProblemDetails.

This phase delivers a real SQL-backed catalogue, immutable entitlement snapshots and price records, one current subscription per account, durable once-per-account trial claims, scheduled lower-plan intent/cancellation, immutable persisted estimate snapshots, coupons and audit events. It does **not** implement checkout, payment authorization, mandates, charges, settlement, invoices, tax, renewals, refunds, notifications, coupon reservations/redemptions, physical-device registration or browser-installation tracking. No configuration boolean can enable payments: there is no payment integration or paid-activation endpoint. Even a 100% coupon never activates paid service.

Free, Basic, Professional, Business and Enterprise are seeded as published tiers. Paid monthly/quarterly/yearly placeholders have **null amounts and are inactive**; API `prices` omits null placeholders because its amount field is non-nullable. No commercial prices are invented. The initial proposed, administrator-configurable concurrent-session limits are respectively **1, 1, 2, 5 and 10**; these are not approved commercial commitments or physical device counts. Only `MaxActiveSessions` is executable; no unimplemented feature is advertised as enforced.

### Entitlement lifecycle and session recovery

Free is provisioned lazily and race-safely on account lookup/request/login/refresh. This covers both old and newly created users without changing signup's existing verification transactions. Catalogue administration does not mutate existing subscribers' frozen entitlement versions. The unique designated Free plan cannot be duplicated, deactivated, hidden, given a trial or assigned recurring paid prices.

An explicit no-card trial grants the latest published Professional version for exactly seven server-UTC days. A unique per-user claim survives expiry, cancellation and plan changes. Authorized card/UPI trial requests return **503** without consuming a claim. Trial expiry always falls back to Free without charging. Cancellation retains existing trial access until its original boundary; it cannot restart a trial.

Paid service periods are half-open `[start,end)`. No public/admin API creates a paid subscription. Lifecycle code supports legitimate future imported/settled periods, but the eventual gateway integration must validate and persist authoritative settlement evidence before paid activation. Local cancellation only sets renewal intent and retains paid access until the existing boundary; gateway-linked records return **409**, never a fake provider-cancel success. A downgrade must target the latest published, active, lower-tier plan during a current paid period. It stores intent only: **an unpaid scheduled paid target is not activated at expiry; Free is the safe fallback**. Paid renewals and downgrade charging require the future verified gateway implementation.

Expiry is materialized transactionally on authenticated account lookup, sign-in, refresh and billing operations, not just `GET me`; a stopped worker cannot extend access. Dormant accounts can retain stale stored status until their next request. Admin summaries report their effective time-based Free fallback. There is intentionally no renewal/background payment scheduler in this phase.

All billing/user admission changes serialize per user, taking a shared catalogue transaction lock before the user row; administrator edits take the exclusive catalogue lock. Entitlements update the existing `dbo.Users.MaxActiveSessions`. Only the existing User role is session-limited; administrators retain the existing exemption. Manual SQL edits to Users.MaxActiveSessions are overwritten from the subscription snapshot. When expiry reduces the limit and the account has excess sessions, **all** its sessions are revoked and its token version advances: no arbitrary browser wins. The user must sign in again and may use the existing explicit replace-sessions flow. If not over the lower limit, existing valid sessions remain. These are concurrent refresh-session families, not physical hardware counts.

### Catalogue and coupon administration

`BillingPlan.version` is an **opaque optimistic catalogue revision**, incremented on edit, publish, activation and price changes. Send the latest returned value on every mutation; stale values return 409. It is intentionally distinct from the internal immutable entitlement-version number. `status` is `Draft` or `Published`; `isActive` is independent. GET admin plans returns each tier's latest draft/current version; GET user catalogue returns only the latest published public active version and its active approved prices. Older agreements remain attached to their original snapshot.

Creating/editing a tier appends a draft entitlement snapshot; explicitly publish it with `POST plans/{id}/publish {version}`. Draft prices are hidden until publication. Published versions are not edited in place. Each price POST creates an immutable new price and deactivates the conflicting offer for that version/currency/interval; old amounts and quote references remain unchanged. Version edits do not silently copy commercial offers: administrators must explicitly add prices to a new entitlement version. INR is the only supported offer currency; intervals are 1/3/12 calendar months, amounts positive, at most two decimals, capped at INR 1,000,000,000. Free cannot have a price.

Coupons are created inactive; edit and activation use optimistic `version`. Codes are normalized uppercase, bounded and unique. Percentage is `(0,100]` without currency; fixed amount requires INR and is capped at INR 1,000,000,000. Windows are `[startsAt,endsAt)` with optional end; redemption caps are positive and per-user limits 1–1000, not greater than a configured total cap. All otherwise eligible paid offers are in scope; no stacking, minimum spend, recurring commitment or hidden scope is implied by this contract. Quotes validate current activity, windows, currency and applied global/per-user usage, clamp discounts to the eligible nonnegative subtotal, and consume/reserve nothing. Redeemed coupon definitions cannot be rewritten. Deactivation is the supported logical deletion; financial/audit records are never hard-deleted by these APIs.

`GET /api/admin/billing/subscriptions` remains a JSON **array**, with `page` (1–100000, default 1) and `pageSize` (1–100, default 50). It includes legacy accounts as effective Free even before lazy provisioning. There is no unbounded subscriptions endpoint or total-count wrapper.

### Estimate calculation and persistence

Free/trial quotes charge the full offered amount and generate no credit. Paid upgrade estimates require a strictly higher tier and the same currency and calendar-month cycle, preserving actual paid-period boundaries. Proration uses exact UTC duration ticks, not fixed 30/90/365-day months. Credit uses only eligible net paid-service amount **with a non-null settlement source reference**; missing amount/reference generates zero credit. No public API can create that settlement evidence. Unsupported cycles/currencies, missing paid-period metadata and negative/refund-policy cases return explicit 409 conflicts.

SQL guards reject updates/deletes of issued quote snapshots and lifetime trial claims, amount/definition changes to price rows, and edits/deletes of published entitlement versions. Offer activation remains mutable; publishing a draft remains allowed. Credit/debit lines are rounded separately to INR minor units, midpoint away from zero; a single coupon applies to their nonnegative net service subtotal. Persisted quotes retain target price/amount/version, subscription revision/periods/eligible paid amount, coupon definition snapshot, calculation timestamp/version and rounding policy. Repricing or coupon edits cannot rewrite these snapshots. Estimates expire after 15 minutes; there is no acceptance/checkout endpoint to consume or replay them. `taxAmount` stays **null**, `paymentAvailable`/`paymentsEnabled` stay **false**, and every response clearly states that gateway/tax configuration is absent and the result is not a payable invoice. Do not treat displayed total as a finalized tax-inclusive payable amount.

Billing transitions and administrator edits append safe durable `billing.Events` records and existing `dbo.AdminActivity` entries in the originating transaction. They contain account/actor linkage and no credentials, authorization payloads or card/UPI data. Provider-backed workflows, stronger operational retention/settlement controls and reconciliation are intentionally future phases.

Validation command (isolated outputs avoid overwriting the running debugger's binaries):

```powershell
dotnet test .\Application.Identity\Application.Identity.Tests\Application.Identity.Tests.csproj --artifacts-path .\artifacts\billing-validation --verbosity minimal
```

The delivered suite passed **155 tests, zero failures** (including 28 billing tests and repeat-run migration fixtures). The normal Visual Studio build/hot-reload attempt reported `ENC0046` because the application is being debugged. Source changes have **not** been applied to that running app; a controlled restart is required after the verified-backup/migration/deployment steps. No process was stopped by this implementation.
