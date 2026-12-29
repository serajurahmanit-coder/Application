# Workspace frontend

Angular 21 standalone application with responsive login/signup, a general-user dashboard, an administrator dashboard with User Management, and a shared Profile page. The general dashboard fetches actual sample weather data from Core API. Administration manages accounts and reads live summaries, a paginated directory and a durable activity log from Identity API.

## Run locally

Use Node.js 24 LTS (or another Angular 21-supported version) and npm.

1. In SQL Server, run `Application.Identity\Application.Identity.Repositories\Database\001_CreateIdentitySchema.sql`, then `002_RefreshAfterAccessExpiry.sql`, then `003_EmailVerification.sql` against `ApplicationIdentity` if not already applied. Migration 003 adds `Email`, `NormalizedEmail`, `MobileNumber` and `EmailConfirmedAt` to `dbo.Users` and creates `dbo.EmailVerificationCodes`; it is safe to re-run.
2. Run `Application.Identity\Application.Identity.Repositories\Database\004_DevelopmentMobileOtp.sql`, then `005_AdminActivity.sql`, then `006_UserManagement.sql`, then `007_UserNames.sql` against the same database. All are idempotent. Migration 006 consolidates multiple roles to Admin when present (otherwise User) and assigns User to previously unassigned accounts; review unexpected custom roles before proceeding. No accounts/passwords are deleted or reset. Development defaults to simulated mobile OTP for signup; Profile password-change notifications still require SMTP.
3. Start both API projects in Visual Studio: Identity using its **https** profile (`https://localhost:7141`), Core using its **http** profile (`http://localhost:5078`, matching the existing local setup). Configure the database connection and the same JWT issuer, audience and signing key in both APIs as before. No signing key belongs in Angular. For local Core HTTPS instead, use its **https** profile and update the `/core/**` proxy target to `https://localhost:7250` with `secure: false` for its development certificate.
4. In a terminal at the solution folder:

```powershell
Set-Location .\Application.Web
npm ci
npm start
```

5. Open `http://localhost:4200`. Choose **Create an account**, enter your first name, optional middle name, last name, email, mobile number and a 12-1024 character password, then confirm it. In Development, the **Test mobile OTP** page displays a random 6-digit code; enter it, then sign in with email/password. No SMS or email is sent in this mode. With test mode disabled, signup uses the preserved email verification flow.

New signup accounts always receive the **User** role. Public signup cannot create administrators. The server generates an immutable login user ID for new accounts; sign in using that ID or the email address (maximum 100 characters, case-insensitive uniqueness). Existing login IDs and passwords are preserved. Mobile numbers need 10-15 digits with an optional leading `+`; spaces, hyphens and brackets are removed before saving (for example `+919876543210`). Existing accounts without an email keep signing in with their user ID. Authentication endpoints share the API's 10 requests/minute per-IP limit.

## Fixed roles and business modules

The fixed roles are **Super Admin**, **Admin**, **Manager**, **Support**, **Accountant**, and **User**. Current roles come from `/api/auth/me`; client guards improve navigation only, while APIs independently enforce current database permissions.

| Role        | Access / landing                                                                          |
| ----------- | ----------------------------------------------------------------------------------------- |
| Super Admin | Full access; `/admin` and read-only `/permissions` matrix                                 |
| Admin       | Manage Users only; `/admin`; no billing administration or Super Admin mutation/assignment |
| Manager     | Customer CRUD; `/customers`                                                               |
| Support     | Handle tickets, progress/reopen/resolve with resolution; `/tickets`                       |
| Accountant  | Verified payment history, CSV export and paginated subscription reports; `/payments`      |
| User        | General dashboard; `/home`, create/view own linked-customer tickets                       |

Managers enter customer name/contact and the GUID of an existing **User** account (not its email/login ID). The API verifies the link. Ticket creation is scoped to that link; Super Admin can choose a customer explicitly. Search/paging are local for customer/ticket/payment arrays, while subscription reports use server pages of 50. Forms support cancel/Escape without writes and preserve failed requests for retry; successful mutations use the bottom-right ToastService. Customers with tickets cannot be deleted.

Before deployment, apply the fixed-role migration and Core business-module migration 012 and Razorpay migration 013 after existing migrations. Existing Admin accounts are upgraded to Super Admin by migration; subsequent Admin assignments intentionally have users-only access. Restart both APIs and Angular after proxy/config changes. `proxy.conf.cjs` routes customers, tickets, payments, reports, and billing to Core before Identity’s generic API route.

## Subscription foundation

- General users open **My subscription** from the dashboard; administrators can open it from their profile menu. The protected `/subscription` page shows the current package, trial expiry, concurrent-session limit and published prices.
- **Start 7-day Professional trial** requires confirmation; Cancel does not call the API. No-card trial does not collect payment details. The automatic-renewal trial is explicitly unavailable until a supported payment provider is integrated.
- Pricing buttons request a persisted server quote with an optional coupon. The breakdown shows credit, service charge, discount and an explicit unconfigured tax amount. A quote is not a payment or a paid subscription. Checkout is enabled only when both the catalog and quote explicitly advertise payment availability. The UI loads the official Razorpay Checkout SDK, accepts only a public test key, obtains an order from `/api/billing/checkout/orders`, then sends provider references/signature to `/api/billing/checkout/verify`. Only the verified API response updates subscription access. No secret is stored in Angular; dismissal, failure and invalid responses never grant paid access. Checkout remains honestly unavailable unless Core is configured with server-side `Razorpay:KeyId` (a public `rzp_test_` key), `Razorpay:KeySecret`, and `Razorpay:WebhookSecret`. Apply Core migration 013 after 012. Never put either secret in Angular. Pending capture or failed verification leaves access unchanged and offers **Retry payment verification** using the same references, without creating another order/charge; contact Support for repeated conflicts. Provider integration also exposes the signed `/api/billing/checkout/webhook` callback.
- **Super Admin: Hamburger > Subscription management** expands like User Management, with **View plans**, **Add plan**, **View coupons**, **Add coupon** and **User subscriptions**. View entries open the matching section at `/admin/subscriptions`, with its own heading (View plans, View coupons or User subscriptions), not a tabbed overview. The same accessible hamburger remains available on every billing administration page; no Back to administration button is needed. Add actions are in the drawer and open a creation popup after loading, without saving until confirmed. The page supports version publication, immutable monthly/quarterly/yearly INR prices, activation/deactivation, coupons and user subscriptions. Popups support Cancel/cross/Escape without mutation; errors leave the form open, and stale versions return explicit conflicts. Free cannot be deactivated.
- Coupons support Percentage (up to 100) or Fixed INR amount, with at most two decimal places. Maximum uses per user is 1-1000; an optional overall redemption cap must be at least that per-user limit. Leave the overall cap blank for no overall cap. Validation identifies the invalid field rather than reporting all rules together.
- Session limits refer to active sign-ins, not physical devices. Role authorization is independent: paying never grants Admin. Razorpay checkout is test-mode only and does not change roles. Live commercial rollout, invoices, taxes and browser-device registration require separate production validation; final prices must be entered by a Super Admin.
- Billing endpoints are hosted by **Core API** (port 5078) at `/api/billing/*` and `/api/admin/billing/*`; `proxy.conf.cjs` routes these two prefixes to Core before the generic `/api/**` Identity rule (restart `ng serve` after changing it). The bearer-token interceptor is reused. User subscriptions are browsed in server-side pages of 50 records; a failed page load retains the previously loaded page with an explicit warning.
- Before running billing, verify a database backup, apply missing Identity migrations 001-009 in order, then `Application.Core\Application.Core.Repositories\Database\010_Billing.sql`, and restart Identity. The existing debug process cannot hot-reload these changes (ENC0046). Migration 010 has not been applied to the local database by this implementation. See the Identity README for rollout details; do not assume the running API is updated just because Angular is available.

## General user and administrator dashboards

- After login, `/api/auth/me` returns the account's current database `roles` (a one-element array for API compatibility). Super Admin and Admin go to `/admin`; Manager, Support and Accountant go to their dedicated module landing pages; User goes to `/home`. Each user has exactly one assigned role through application writes. Sign in with email or user ID; admin-managed IDs and emails can differ.
- `/home` is the general-user dashboard: own profile, token expiry, protected Core API sample data and sign-out. General users attempting `/admin` are redirected back with an access-denied notice. Admins opening `/home` are routed to their admin dashboard.
- `/admin` has account totals, administrator/general counts, verification-pending counts, activity count for the last 24 hours, a paginated user directory (roles/contact/account status) and an activity log. Use **Refresh dashboard** for new records. Pages contain 20 rows; API page sizes are bounded to 1-100. Counts/pages may change while new events arrive.
- Identity user-management endpoints require a valid JWT **and** the current database-backed Admin/Super Admin user-management permission. Billing administration and the fixed-role overview are Super Admin-only. Anonymous callers receive 401; general, disabled, locked or unverified accounts receive 403. A stale credential version receives 401 once MVC account validation runs. Removing the required role blocks the next protected request even with an existing token. Client role claims or editing Angular state cannot grant API access.
- **Public signup always creates only `User`** and has no role picker. Extra `roleName`, `roles` or `isAdmin` JSON properties cannot alter its hard-coded server role. Only an authenticated, current Admin can create/promote Admin accounts from User Management.

To create a separate admin account, use the existing trusted **interactive** provisioning command from the solution folder:

```powershell
dotnet run --project .\Application.Identity\Application.Identity --launch-profile https -- --provision-user workspace-admin Admin
```

The command securely prompts for and hashes a new password (12-1024 characters); no password is passed in command history. Ensure the Identity connection configuration points to the intended database. Already-provisioned Admin users can simply log in. Publicly registered accounts are not automatically promoted.

### User Management and Profile

The admin dashboard and popups share a consistent font and type scale. Directory row text, contact details, badges and avatar initials use 13px; headers remain 12px. All app buttons (including button-styled links and menu actions) use 12px labels via the global stylesheet; control dimensions and click targets are unchanged. User avatars and action-menu accents use the website's green brand tokens. Long grid content wraps, row-action icons stay pinned to the right while table data scrolls, and popup fields scroll independently so the header and action buttons remain visible on smaller screens.

On **Users**, **Search users** filters immediately on every character; no Search button or Enter is required. Typing, clearing, sorting and user pagination make **zero API calls**. The dashboard loads every user-directory page into an in-memory cache on initial load and Refresh (also after successful account changes). Search matches names, login ID, email/mobile, roles, status and verification across all cached pages. Clear search restores the directory. Click a data-column heading to sort ascending, then descending; Actions are not sortable. Filtering and sorting happen locally before pagination, and matched counts reflect the filter. Refresh preserves the filter and loads database changes; changes made elsewhere are not visible until refresh. Search is a literal case-insensitive substring (up to 200 characters), not a wildcard expression. Search and sort changes return to page 1; activity-log queries are unchanged. Loading the complete directory costs more requests and browser memory for large directories. The API's server-side search/sort parameters remain available to other clients.

1. On `/admin`, use the hamburger in the far-left header to open the left-side navigation drawer. **Activity tracking** opens the activity-only view; **User Management > View Users** opens the user-directory-only view with live search and row actions. There are no Activity/Users tabs. **User Management > Add user** opens the creation popup. In View Users, use row icons for view, update, deactivation and password reset. The background is dimmed; close the drawer using its close button, Escape, or a click outside it. Keyboard focus stays inside the drawer while it is open. The far-right profile icon opens **Manage profile**, **Change password** and **Sign out**.
2. **Add user**, beside Refresh dashboard in **View Users** or in User Management, opens a popup. It is not shown in Activity tracking. Close it with the cross, Cancel or Escape without saving; Save user submits the account. It accepts first name, optional middle name, last name, email, mobile number, exactly one of the six fixed roles (Admin cannot assign Super Admin), active status and a manually entered/confirmed temporary password (12-1024 characters). Admin-provisioned accounts use `IsManagedAccount = 1`, can sign in with that password and are **not** falsely marked email/mobile verified. Existing public accounts are not converted to managed accounts when edited.
3. Each **Users** row shows an initials avatar, role badge, status indicator, **Update** (pencil), **Delete** (trash) and a **three-dot More actions** button. More actions opens **View**, **Change password** and **User activity**; Change password keeps the existing administrator temporary-password reset flow. The menu closes on outside click or Escape and supports keyboard Tab navigation. Each action opens its existing popup; use the cross, Cancel or Escape to close without saving. Hover over an icon for its action; accessible names are also available to screen readers. View is read-only. Delete requires confirmation and only deactivates the account; it is never permanently deleted. Update can reactivate an account by checking Active (legacy accounts without contact details must enter valid details). Contact changes reset corresponding verification; public accounts may need to verify again. Updates and deactivation revoke sessions.
4. **Reset password** lets Admin manually enter/confirm a new temporary password for permitted listed users (Admin cannot reset a Super Admin). It clears login lockout and revokes existing sessions. Share the temporary password securely, outside the application. No password is emailed. A first-login password change is **not enforced**; the user can change it from Profile.
5. The last usable Super Admin cannot be inactivated, demoted or made verification-pending by contact edits. Management writes serialize using a database transaction/application lock. Stale forms return 409 rather than overwrite newer data: refresh the dashboard and reopen the user editor. Editing/resetting your own admin account sends you back to login.
6. The admin profile icon links to **Manage profile** to edit the signed-in admin's own first/middle/last names, email and mobile (current role is preserved; login ID is read-only); successful save signs them out. Contact verification and last-admin safeguards still apply. **Change password** opens the same self-service password flow also available to general users. Enter current password, new password and matching confirmation. `POST /api/auth/change-password` validates the current password, changes the hash and revokes sessions transactionally, **then** sends a generic security email (never the password). This is an after-change notification, not an OTP approval flow.
7. On success, Profile clears memory tokens and asks you to sign in again. Its response explicitly separates `passwordChanged` and `notificationSent`. SMTP failure/timeout returns `passwordChanged: true, notificationSent: false`; the UI warns that the password **already changed**. Do not retry the old password. The error is logged without email/password/token values. No automatic mail retry is promised; a timeout cannot prove whether the SMTP server accepted a message. Accounts without email receive 409 before any change, asking Admin to add an email first.

Names use the same validation in signup, administration and profile forms and on the server: first/last required, middle optional, each up to 100 characters after trimming and Unicode NFC normalization. Unicode letters and combining marks, internal spaces, straight/curly apostrophes and hyphens are accepted; digits, control characters and other punctuation are rejected. Single-letter names are supported. Existing accounts without names are shown using their original ID until real names are supplied; IDs are never parsed into fabricated names. Full names appear in dashboards and the directory; the generated login ID remains available read-only in View/Profile.

Admin write APIs: `POST /api/admin/users` takes `{ user: { firstName, middleName, lastName, email, mobileNumber, role, isActive }, temporaryPassword }`; `PUT /api/admin/users/{id}` takes the user fields plus the directory's `revision`; `POST /api/admin/users/{id}/password` takes `{ temporaryPassword, revision }`; `POST /api/admin/users/{id}/deactivate` takes `{ revision }` and leaves the record intact. Edits/reset/deactivation use optimistic revision checking. Password confirmation is checked by the admin form; the API enforces password length and role/contact validation. Never put passwords in URLs, logs or shell arguments.

### Database changes (migration 006)

| Table           | Change                                                                  | Purpose                                                                                                                                                     |
| --------------- | ----------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Users`         | `CreatedAt`, `UpdatedAt`, `PasswordChangedAt` (nullable datetimeoffset) | Actual new-account/mutation timestamps; unknown legacy dates remain null.                                                                                   |
| `Users`         | `TokenVersion` (int, default 0)                                         | Credential/account revision for stale-edit detection and Identity token invalidation.                                                                       |
| `Users`         | `IsManagedAccount` (bit, default 0)                                     | Explicit trusted provisioning; does not claim contact ownership or convert public/test accounts.                                                            |
| `UserRoles`     | Unique index on **UserId**                                              | At most one mapping per user; application transactions ensure a role exists on creation/update. Do not make RoleId unique: many users may share Admin/User. |
| `AdminActivity` | `TargetUserId`, `Details` (nullable)                                    | Actor vs affected user and safe field-change descriptions.                                                                                                  |

`Users -> UserRoles` is one-to-one for application-managed assignments; `Roles -> UserRoles` remains one-to-many. Direct SQL writers must preserve the role assignment invariant and should not be granted application-account modification permissions unnecessarily.

### Activity tracking scope

The activity grid includes device estimate, coarse browser/OS, server-observed IP and location availability. Expand **Connection details** for application host, session reference, safe reason code and correlation ID. Old rows display Not recorded/Unavailable. MAC addresses are not available to a web app; no hardware identity or exact address is claimed. User-Agent is spoofable and laptop/desktop cannot be reliably distinguished. Public IP geolocation is not configured and no IP is sent to an external provider; local/private connections are labelled accordingly. Application host identifies the requested app host, not Windows/AD membership or a verified email domain. Behind the Angular proxy, the observed IP may be the proxy/loopback address. Forwarded-IP headers are not trusted automatically. IP/session metadata should remain Admin-only with a deployment-specific retention policy.

Migration 005 starts tracking new activity; no historical events are fabricated. Successful login, incorrect-password attempts for an available account, token rotation and logout are now written for **all roles** alongside their authentication state changes. Previously these authentication events were recorded only for administrators; earlier general-user history cannot be recovered. Connection metadata requires migration **008** before the updated API starts. In **View Users > three dots > User activity**, administrators see paginated events where the selected account is the actor **or target**, including account changes made by another administrator. Refresh and pagination retain the user filter; **All activity** returns to the full feed, and **Back to users** returns to the directory. `GET /api/admin/activity?userId=<account-guid>&page=1&pageSize=20` is Admin-only, validates the optional GUID, and applies the same filter to rows and total count. Authenticated requests to admin endpoints are recorded before response headers, including rejected access attempts and validation errors. The activity page can therefore include attempts by non-admin accounts, marked by their HTTP status. Anonymous calls are rejected but are not stored in this account-linked log.

Migration 006 adds transactional `UserCreated`, `UserUpdated`, `PasswordReset` and self-service `PasswordChanged` events; recoverable deactivation also records `UserDeactivated`. Rows contain actor ID, optional target user ID/safe change details, action, HTTP status, server timestamp and (for admin endpoint requests) method/route template. Names are resolved from the current user directory; deleted accounts retain their IDs. Query strings, request bodies, passwords, tokens and OTPs are not stored. Reading the dashboard generates its own access events; these appear on a subsequent refresh. This is application activity reporting, not tamper-proof external auditing; it does not track arbitrary browser clicks, direct SQL changes, offline provisioning or unrelated Core API calls. Set appropriate database permissions/retention for a production deployment.

## Free development mobile OTP (not real phone verification)

`Application.Identity\Application.Identity\appsettings.Development.json` sets `DevelopmentMobileOtp:Enabled` to `true`. This is a local simulator: no SMS provider, App Password or credits are needed. It does **not** prove possession of a phone number.

- Signup generates a login user ID, also accepts email for sign-in, and stores the normalized mobile number. It creates a **development-only** mobile account with a separate verification code row; it does not mark the email verified.
- `POST /api/auth/signup` returns `verificationMethod: "mobile-test"`, `mobileNumber`, `developmentCode` and `codeExpiresAt`. Angular keeps the test code in memory and shows it on `/verify-mobile`; it is not saved in browser storage, navigation history or logs.
- `POST /api/auth/verify-mobile` accepts `{ "email": "signup@example.com", "code": "012345" }`. The email identifies the signup account, not the delivery channel. The server checks its hashed code, expiry and attempt count, then sets `MobileConfirmedAt` and deletes the single-use code.
- Test codes expire after **10 minutes**, stop working after **5 wrong attempts**, and can be regenerated after **60 seconds** using `POST /api/auth/resend-mobile` with `{ "email": "signup@example.com" }`. A new code invalidates the previous one. Cooldown/unknown/already-verified accounts return 202 without a code.
- Login before verification returns 403 with `verificationMethod: "mobile-test"`, allowing Angular to resume the test page. Login still requires the correct password afterwards.
- After reloading the verification page, the code is lost from memory. Request another after the server's 60-second cooldown; the email can be entered manually if necessary.
- Test endpoints return **404** when disabled. Enabling this flag outside Development causes **startup failure**. Even confirmed test accounts cannot login, refresh or fetch their Identity profile when the flag is disabled. Never run this mode for real users or expose the development server publicly.
- Existing email/legacy accounts keep their existing flow; they are not silently converted. Use a new email for a mobile-test signup. Do not copy test accounts or development signing credentials into a production database.

To restore email OTP for **new signups**, set `DevelopmentMobileOtp:Enabled` to `false` in the Development settings and restart Identity. Existing mobile-test accounts remain test-only. For real mobile ownership verification, replace the simulator with a paid SMS provider; never expose real OTPs through an API response.

## Email verification (preserved)

- Codes are 6 digits, single-use, expire after 10 minutes and stop working after 5 wrong attempts. Only a SHA-256 hash is stored; codes and email addresses are never logged.
- **Resend code** is available after 60 seconds and replaces the previous code. The resend response is the same whether or not the email exists.
- Signing in with a correct password before verification returns `403` and the app opens the verification page.
- If the email cannot be sent, the account is still created; the app shows the verification page so the user can resend once SMTP works.

Gmail setup: enable 2-Step Verification on the Google account, create an **App Password** (Google Account → Security → App passwords), then store the settings as user secrets from the solution folder. Never commit the password or paste it into appsettings files.

```powershell
dotnet user-secrets set "Smtp:UserName" "you@gmail.com" --project .\Application.Identity\Application.Identity
dotnet user-secrets set "Smtp:FromAddress" "you@gmail.com" --project .\Application.Identity\Application.Identity
$p = Read-Host "Gmail App Password" -MaskInput; dotnet user-secrets set "Smtp:Password" $p --project .\Application.Identity\Application.Identity; Remove-Variable p
```

`appsettings.json` already sets `Smtp:Host=smtp.gmail.com`, `Smtp:Port=587` (STARTTLS) and `Smtp:FromName`. Restart the Identity API after changing secrets. In production, provide `Smtp__UserName`, `Smtp__Password` and `Smtp__FromAddress` through a secret store or environment variables.

## Authentication behavior

- Access and refresh tokens are held **in memory only**, never in localStorage/sessionStorage. Reloading the page or closing the tab requires signing in again.
- Protected frontend routes require a session; the APIs remain the real authorization boundary.
- The interceptor sends bearer tokens only to `/api/auth/me`, `/api/auth/change-password`, relative `/api/admin/` and `/core/` requests. On a request after access expiry it rotates the refresh token before calling the API; concurrent requests share one refresh. Refresh is not attempted before expiry.
- Password resets/changes and account updates increment `TokenVersion` and revoke refresh sessions in the same transaction. JWTs now include a non-secret `ver` claim (not roles/contact data). Identity validates the current account and version on authenticated controller calls; existing unversioned tokens are treated as version 0 for compatibility. Concurrent login cannot overwrite a newly reset password.
- A login rejected with `409` and `code: "alreadyLoggedIn"` opens a modal instead of an inline error. **Cancel** or Escape leaves existing sessions untouched and stays on login. **Stay login** revalidates the submitted credentials with `replaceExistingSessions: true`, atomically revokes all previous sessions, increments the token version and signs in here. Failures are shown without claiming success. No credentials or confirmation state are stored in browser storage.
- Core validates JWTs locally, then checks the account/version through Identity `/api/auth/me` for every authenticated controller request (no positive-result cache). Configure Core `IdentityApi:BaseUrl` / `IdentityApi__BaseUrl` to the trusted HTTPS Identity endpoint, locally `https://localhost:7141`. Certificate validation remains enabled. After replacement, old access tokens fail on the next Identity or Core request, without waiting for expiry; the previous browser then returns to login. In-flight requests are not interrupted and idle browsers are not pushed a logout message. Identity validation outages/timeouts fail closed with 503 and are logged; rejected accounts/tokens return 401.
- A rejected token redirects to login. Normal logout revokes the refresh session and clears frontend state after a successful response; errors are displayed for retry. Normal logout alone does not increment the credential version, so its existing access token remains usable until expiry.
- Tokens and passwords are never rendered on the dashboard. Do not put sensitive claims or credentials in frontend configuration.

## API routing and deployment

`proxy.conf.cjs` forwards `/api/**` to Identity and `/core/**` to Core, removing `/core` from the upstream path. This avoids opening API CORS policies for local development. Loopback HTTP for Core and `secure: false` for Identity's local self-signed HTTPS certificate are **development-only**. Use HTTPS with valid certificates for both services in production; never disable production proxy certificate validation.

For production, build the app and serve `dist\application-web\browser` over HTTPS. Configure your web server to proxy `/api/` to Identity and `/core/` to Core (strip `/core`), with upstream TLS validation, and fall back to `index.html` for Angular routes such as `/login`, `/signup`, `/verify-email`, `/verify-mobile`, `/home`, `/admin` and `/profile`. The Angular development proxy is not included in production builds. Keep the existing APIs' user secrets/server configuration out of the web root. For persistent browser login with stronger token isolation, introduce a BFF/HttpOnly-cookie architecture separately.

## Validation

```powershell
npm run build
npm test -- --watch=false
npm run e2e
```

`npm run e2e` first type-checks browser tests using `e2e\tsconfig.json` (NodeNext resolution and `@types/node`), then runs Playwright. The Playwright browser tests use locally installed Microsoft Edge (desktop and mobile viewports) and start their own frontend server on port 4300. Their API responses are intercepted fixtures, while the .NET signup integration tests below use a real temporary SQL database. No browser download is needed when Edge is installed. Close any process using port 4300 before running these tests.

Backend role authorization/audit, email/legacy and development-mobile verification tests (from the solution folder):

```powershell
dotnet test .\Application.Identity\Application.Identity.Tests\Application.Identity.Tests.csproj --filter "FullyQualifiedName~UserManagementTests|FullyQualifiedName~AdministrationTests|FullyQualifiedName~IdentityApiTests|FullyQualifiedName~DevelopmentMobileOtpTests|FullyQualifiedName~SecurityTests"
```

If Identity is running under the debugger, stop and restart it: the new model/interface members cannot be applied through Hot Reload. An isolated CLI build can use `-p:BaseOutputPath=$env:TEMP\ApplicationManagementBuild\` to avoid locked debugger output folders.
