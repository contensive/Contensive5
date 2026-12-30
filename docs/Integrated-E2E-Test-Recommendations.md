# Integrated E2E Test Recommendations

This document defines the test organization, infrastructure, and phased plan for comprehensive Playwright E2E coverage of the Contensive platform. It integrates the agency's shared-site testing workflow (`agency-ops/docs/test-site-testing.md`) with the existing Contensive5 E2E foundation (`tests/e2e/`).

---

## Current State

The Contensive5 repo has a working Playwright E2E suite with:

- **15 test files** across 4 categories (smoke, auth, admin, public)
- **5 Page Object Models** (LoginPage, AdminNavPage, ListViewPage, EditViewPage, PublicPage)
- **Helpers**: ContentApi client, test-data factories, test-page loader
- **Multi-project Playwright config** with auth-state separation (unauthenticated, authenticated, public-with-data)
- **API-driven test data** setup via Content API endpoints

This is a solid Phase 1 foundation. The recommendations below extend it to full platform coverage while aligning with the agency's shared-site workflow.

---

## Agency Integration Requirements

The agency's `test-site-testing.md` introduces constraints that the Contensive5 E2E setup must absorb:

1. **Shared test site with a lock** — `test.sitefpo.com` is shared across jobs and testers. A lease-based lock (`TestLockRemoteMethod`) must be acquired before any live run and released after (even on failure).
2. **Agent + Human parity** — the same tests run both ways: agents call `npx playwright test`, humans run `scripts/test-e2e.cmd`. One command, same tests.
3. **Environment variable alignment** — the agency standardizes on `E2E_BASE_URL`, `E2E_ADMIN_USER`/`E2E_ADMIN_PASSWORD`, `E2E_MEMBER_USER`/`E2E_MEMBER_PASSWORD`, etc.
4. **Test data prefix** — `TEST-E2E-` (not `TEST-`). All test-created data must be identifiable and cleanable.
5. **Restore shared state** — tests that change site settings must restore them before releasing the lock.
6. **Role-based testing** — tests should exercise flows as admin, member, and guest (not just admin).

---

## Environment Variable Alignment

The `.env.example` and `playwright.config.ts` should support both old and new naming conventions (backward-compatible), preferring the agency standard.

| Agency Standard | Current Contensive5 | Resolution |
|---|---|---|
| `E2E_BASE_URL` | `STAGING_URL` | Accept both, prefer `E2E_BASE_URL` |
| `E2E_ADMIN_USER` | `TEST_USERNAME` | Accept both, prefer `E2E_ADMIN_USER` |
| `E2E_ADMIN_PASSWORD` | `TEST_PASSWORD` | Accept both, prefer `E2E_ADMIN_PASSWORD` |
| `E2E_MEMBER_USER` | *(not present)* | Add |
| `E2E_MEMBER_PASSWORD` | *(not present)* | Add |
| `E2E_TEST_EMAIL_TO` | *(not present)* | Add |
| `E2E_MCP_URL` | *(not present)* | Add (defaults to `<base>/mcp`) |

In `playwright.config.ts`:

```typescript
baseURL: process.env.E2E_BASE_URL || process.env.STAGING_URL || "https://test.sitefpo.com",
```

### Revised `.env.example`

```
# Required — the test site URL (default: https://test.sitefpo.com)
E2E_BASE_URL=https://test.sitefpo.com

# Required — admin credentials (HTTP Basic for lock + admin UI tests)
E2E_ADMIN_USER=
E2E_ADMIN_PASSWORD=

# Required — member credentials (logged-in non-admin tests)
E2E_MEMBER_USER=
E2E_MEMBER_PASSWORD=

# Optional — email address for form submissions that ask for email
E2E_TEST_EMAIL_TO=

# Optional — MCP endpoint (defaults to E2E_BASE_URL + /mcp)
E2E_MCP_URL=

# Optional — content GUID for admin list/edit view tests
TEST_CONTENT_GUID=

# Optional — Stripe test-mode read key (payments only)
STRIPE_TEST_READ_KEY=

# Optional — Authorize.Net sandbox credentials (payments only)
ANET_SANDBOX_LOGIN=
ANET_SANDBOX_TRANSACTION_KEY=

# Optional — set to "true" for CI behavior (retries, forbid .only())
# CI=true
```

---

## Test Lock Integration

The shared test site uses a lease-based lock to serialize testers. A new helper and global setup/teardown fixtures wrap every live run.

### New files

```
helpers/
  test-lock.ts          # acquire(), renew(), release(), status()
fixtures/
  lock.setup.ts         # Global setup: acquire lock before all tests
  lock.teardown.ts      # Global teardown: release lock after all tests (even on failure)
```

The lock helper calls `TestLockRemoteMethod` at `https://<base>/TestLockRemoteMethod?action=<status|acquire|renew|release>` with HTTP Basic auth (`E2E_ADMIN_USER`/`E2E_ADMIN_PASSWORD`), returning bare JSON.

### Playwright project wiring

```typescript
// In playwright.config.ts projects array
{ name: "lock-acquire", testDir: "./fixtures", testMatch: /lock\.setup\.ts/ },
// ... all other projects get dependencies: ["lock-acquire"] ...
{ name: "lock-release", testDir: "./fixtures", testMatch: /lock\.teardown\.ts/,
  dependencies: [/* all test projects */] },
```

A periodic renewal timer keeps the lease alive during long runs. The teardown releases the lock unconditionally.

---

## Role-Based Auth Projects

The current config has unauthenticated and admin-authenticated projects. Add a member-authenticated project for logged-in non-admin flows.

### New fixture

```
fixtures/
  member-auth.setup.ts  # Logs in with E2E_MEMBER_USER, saves .auth/member.json
```

### New Playwright project

```typescript
{
  name: "member-setup",
  testDir: "./fixtures",
  testMatch: /member-auth\.setup\.ts/,
  dependencies: ["lock-acquire"],
},
{
  name: "chromium-member",
  use: {
    ...devices["Desktop Chrome"],
    storageState: ".auth/member.json",
  },
  testMatch: /.*\.member\.spec\.ts/,
  dependencies: ["member-setup"],
},
```

### File naming convention (three tiers)

| Suffix | Project | Auth State |
|---|---|---|
| `*.spec.ts` | `chromium` | Guest (unauthenticated) |
| `*.member.spec.ts` | `chromium-member` | Member (logged-in, non-admin) |
| `*.authenticated.spec.ts` | `chromium-authenticated` | Admin |

---

## Site-Settings Restoration

Tests that change site settings (e.g., payment processor method) must restore the original value before the lock is released.

### New helper

```
helpers/
  site-settings.ts      # get/set site properties via MCP or admin API, with restore-on-teardown
```

The helper captures the original value in `beforeAll`, and an `afterAll` restores it — even on failure. This satisfies the agency requirement: "a run notes each setting it changes and puts it back before releasing the lock."

---

## Human Runner Script

Create `scripts/test-e2e.cmd` at the repo root so a human can run the full suite with one command, no Playwright knowledge needed.

```
scripts/
  test-e2e.cmd          # Windows: loads .env, acquires lock, runs tests, releases
  test-e2e.sh           # Unix equivalent
```

The script loads the `.env` file, runs `npx playwright test` (which triggers the lock fixtures), and exits with the test result code. Arguments are forwarded, so `scripts/test-e2e.cmd --grep @smoke` runs smoke only.

---

## Test Data Prefix

Update `helpers/test-data.ts` to use `TEST-E2E-` instead of `TEST-`:

```typescript
export const TEST_PREFIX = "TEST-E2E-";
```

This aligns with the agency convention and avoids collision with manually created `TEST-` records on the shared site.

---

## Test Categories

Tests are organized into 12 categories. Each category maps to a directory, a set of auth roles, and a run-tier tag.

| # | Category | Directory | Auth Roles | Tag |
|---|----------|-----------|------------|-----|
| 1 | Smoke | `tests/smoke/` | Guest + Admin | `@smoke` |
| 2 | Authentication | `tests/auth/` | Guest (logs in/out) | `@feature` |
| 3 | Admin Navigation | `tests/admin/nav/` | Admin | `@feature` |
| 4 | Admin Content CRUD | `tests/admin/content/` | Admin | `@feature` / `@regression` |
| 5 | Admin Tools | `tests/admin/tools/` | Admin | `@regression` |
| 6 | Public Pages | `tests/public/` | Guest | `@feature` |
| 7 | Content API | `tests/api/` | Admin (HTTP Basic) | `@feature` |
| 8 | Permissions | `tests/permissions/` | Admin + Member + Guest | `@regression` |
| 9 | Email & Comms | `tests/email/` | Admin | `@regression` |
| 10 | File Management | `tests/files/` | Admin | `@regression` |
| 11 | Error Handling | `tests/errors/` | Guest + Admin | `@feature` |
| 12 | Performance | `tests/performance/` | Guest | `@regression` |

### Category descriptions

**1. Smoke** — site is reachable, homepage loads, login form renders, admin dashboard accessible with auth. Run on every deploy.

**2. Authentication** — login with valid/invalid credentials, logout invalidates session, session persists across reload, protected routes redirect to login, password recovery flow, login-by-email OTP.

**3. Admin Navigation** — sidebar renders all portals, dashboard link works, navigate to content list via cguid, recent items track correctly.

**4. Admin Content CRUD** — list view renders with row count, edit view renders form fields, create/save/delete records, search and filter, pagination, field type rendering (text, lookup, boolean, date, file, etc.), bulk operations.

**5. Admin Tools** — find & replace, DB schema tool, content schema tool, file manager, custom reports. Each tool loads and executes its primary function.

**6. Public Pages** — page renders with headline and template, page title and meta description, parent/child page hierarchy, link alias resolution, canonical URL, content commands (`{% %}` syntax), 404 for nonexistent pages.

**7. Content API** — page CRUD endpoints return correct JSON structure, alias add/remove, resource list, error responses for invalid input. These are contract tests against the REST endpoints.

**8. Permissions** — the same resource accessed as admin, member, and guest produces correct allow/deny behavior. Admin sees edit controls, member sees content only, guest gets redirected. Content-level permissions enforced.

**9. Email & Comms** — email queue populates when a system email triggers, email template renders in admin, bounce list management, unsubscribe link works. (Actual delivery is not tested — verify the queue, not SMTP.)

**10. File Management** — library file upload via admin, file appears in library list, CDN file URL is accessible, file manager tool navigation, favicon serves correctly, robots.txt renders.

**11. Error Handling** — 404 page renders for nonexistent URLs, 403 for unauthorized admin access, malformed query parameters don't crash, missing content GUID handled gracefully.

**12. Performance** — page load time baselines for homepage, admin dashboard, and a content-heavy public page. Cache-hit vs. cache-miss comparison. These are threshold assertions, not load tests.

---

## Directory Structure

```
tests/e2e/
  fixtures/
    auth.setup.ts                    # (existing) Admin login, save session
    member-auth.setup.ts             # (new) Member login, save session
    test-pages.setup.ts              # (existing) Create public test pages via Content API
    admin-data.setup.ts              # (new) Create admin test data (users, groups, etc.)
    lock.setup.ts                    # (new) Acquire test-site lock before all tests
    lock.teardown.ts                 # (new) Release test-site lock after all tests
  helpers/
    content-api.ts                   # (existing) Content API client
    admin-api.ts                     # (new) Admin CRUD helpers for data setup
    test-lock.ts                     # (new) Lock acquire/renew/release/status
    site-settings.ts                 # (new) Site property get/set with restore-on-teardown
    load-test-pages.ts               # (existing) Test page data loader
    test-data.ts                     # (existing, updated prefix to TEST-E2E-)
  pages/
    login.page.ts                    # (existing)
    admin-nav.page.ts                # (existing)
    list-view.page.ts                # (existing)
    edit-view.page.ts                # (existing)
    public-page.page.ts              # (existing)
    admin-tools.page.ts              # (new) Tool pages
    file-manager.page.ts             # (new) File/library UI
    error-page.page.ts               # (new) Error page assertions
  tests/
    smoke/                           # Category 1 — site health
      homepage.spec.ts
      favicon.spec.ts
      login.spec.ts
      admin-dashboard.authenticated.spec.ts
    auth/                            # Category 2 — authentication workflows
      login-errors.spec.ts
      logout.spec.ts
      protected-access.spec.ts
      session.authenticated.spec.ts
      password-recovery.spec.ts          # (new)
      login-by-email-otp.spec.ts         # (new)
    admin/
      nav/                           # Category 3 — admin navigation
        admin-nav.authenticated.spec.ts
      content/                       # Category 4 — admin CRUD
        list-view.authenticated.spec.ts
        edit-view.authenticated.spec.ts
        create-record.authenticated.spec.ts  # (new)
        delete-record.authenticated.spec.ts  # (new)
        field-types.authenticated.spec.ts    # (new)
        search-filter.authenticated.spec.ts  # (new)
      tools/                         # Category 5 — admin tools
        find-replace.authenticated.spec.ts   # (new)
        file-manager.authenticated.spec.ts   # (new)
        content-schema.authenticated.spec.ts # (new)
    public/                          # Category 6 — public page rendering
      page-rendering.spec.ts
      page-metadata.spec.ts
      page-hierarchy.spec.ts
      link-alias.spec.ts
    api/                             # Category 7 — Content API contracts
      page-crud.authenticated.spec.ts    # (new)
      page-alias.authenticated.spec.ts   # (new)
      api-errors.authenticated.spec.ts   # (new)
    permissions/                     # Category 8 — role-based access
      admin-access.authenticated.spec.ts # (new)
      member-access.member.spec.ts       # (new)
      guest-access.spec.ts               # (new)
    email/                           # Category 9 — email & communications
      email-queue.authenticated.spec.ts  # (new)
      email-template.authenticated.spec.ts # (new)
      unsubscribe.spec.ts               # (new)
    files/                           # Category 10 — file management
      library-upload.authenticated.spec.ts # (new)
      cdn-files.authenticated.spec.ts    # (new)
      robots-txt.spec.ts                 # (new)
    errors/                          # Category 11 — error handling
      not-found.spec.ts                  # (new)
      forbidden.spec.ts                  # (new)
      malformed-input.spec.ts            # (new)
    performance/                     # Category 12 — performance baselines
      page-load.spec.ts                  # (new)
      cache-effectiveness.spec.ts        # (new)
scripts/
  test-e2e.cmd                       # (new) Human runner — Windows
  test-e2e.sh                        # (new) Human runner — Unix
```

---

## Run Tiers and Tagging

Each test is tagged in its `test.describe` title for selective execution:

```typescript
test.describe("@smoke Admin dashboard loads", () => { ... });
test.describe("@feature Edit view renders fields", () => { ... });
test.describe("@regression Edit view all field types", () => { ... });
```

| Tier | Tag | When to Run | Typical Count |
|------|-----|-------------|---------------|
| Smoke | `@smoke` | Every deploy, every PR | 10-15 tests |
| Feature | `@feature` | Every deploy, CI pipeline | 50-80 tests |
| Regression | `@regression` | Nightly, on-demand | 150+ tests |

### npm scripts

```json
{
  "test": "npx playwright test",
  "test:smoke": "npx playwright test --grep @smoke",
  "test:feature": "npx playwright test --grep '@smoke|@feature'",
  "test:regression": "npx playwright test",
  "test:category": "npx playwright test tests/admin/content/",
  "test:headed": "npx playwright test --headed",
  "test:debug": "npx playwright test --debug",
  "report": "npx playwright show-report"
}
```

---

## Execution Modes

| Who | Command | What Happens |
|---|---|---|
| Agent | `npx playwright test` | Full suite; lock acquired/released by fixtures |
| Agent | `npx playwright test --grep @smoke` | Smoke tier only |
| Agent | `npx playwright test tests/admin/content/` | One category |
| Human | `scripts/test-e2e.cmd` | Loads env, full suite (lock via fixtures), one command |
| Human | `scripts/test-e2e.cmd --grep @smoke` | Smoke only via script |
| CI | `npx playwright test` with `CI=true` | Full suite with retries, JSON reporter |

---

## Migration from Current Structure

Existing tests fit into the new structure with minimal file moves:

| Current Location | New Location | Change |
|-----------------|-------------|--------|
| `tests/smoke/*` | `tests/smoke/*` | No change |
| `tests/auth/*` | `tests/auth/*` | No change |
| `tests/admin/admin-nav.*` | `tests/admin/nav/admin-nav.*` | Move into subdirectory |
| `tests/admin/list-view.*` | `tests/admin/content/list-view.*` | Move into subdirectory |
| `tests/admin/edit-view.*` | `tests/admin/content/edit-view.*` | Move into subdirectory |
| `tests/public/*` | `tests/public/*` | No change |

The `playwright.config.ts` project `testMatch` patterns use globs and will need updating to handle the new subdirectories.

---

## What NOT to E2E Test

These areas are better covered by integration tests (xUnit) or dedicated tools:

- **Email/SMS delivery** — verify the queue gets populated, not actual SMTP/Twilio delivery
- **Third-party integrations** (Twilio, AWS SES, Stripe internals) — mock at the integration test layer
- **Database internals** — schema correctness, migration scripts belong in xUnit
- **Background task execution** — task scheduling logic belongs in xUnit
- **Performance under load** — use dedicated load testing tools (k6, Artillery), not Playwright
- **Payment processor internals** — test the checkout flow in the browser, verify the charge via read-only API keys; never test processor APIs directly

---

## Implementation Phases

### Phase 1 — Infrastructure Alignment

Do this first, before writing new tests.

- [ ] Align env vars in `playwright.config.ts` (backward-compatible fallback to old names)
- [ ] Update `.env.example` with all agency-standard variables
- [ ] Change `TEST_PREFIX` to `TEST-E2E-` in `helpers/test-data.ts`
- [ ] Create `helpers/test-lock.ts` (acquire, renew, release, status)
- [ ] Create `fixtures/lock.setup.ts` and `fixtures/lock.teardown.ts`
- [ ] Wire lock projects into `playwright.config.ts`
- [ ] Create `fixtures/member-auth.setup.ts` and add `chromium-member` project
- [ ] Create `helpers/site-settings.ts` (get/set with restore-on-teardown)
- [ ] Create `scripts/test-e2e.cmd` and `scripts/test-e2e.sh`
- [ ] Move existing admin tests into `admin/nav/` and `admin/content/` subdirectories
- [ ] Update `playwright.config.ts` testMatch patterns for new subdirectories
- [ ] Verify all existing tests pass with the new structure

### Phase 2 — Expand Core Coverage

High-value, low-risk categories that extend the existing patterns.

- [ ] **Content API contract tests** (`tests/api/`) — page CRUD, alias management, error responses
- [ ] **Error handling** (`tests/errors/`) — 404, 403, malformed input
- [ ] **Admin Content CRUD expansion** (`tests/admin/content/`) — create, delete, field types, search/filter
- [ ] **Tag existing tests** with `@smoke`, `@feature`, `@regression`
- [ ] Update `package.json` with tier-based npm scripts

### Phase 3 — Role-Based and Regression Tests

- [ ] **Permissions tests** (`tests/permissions/`) — admin/member/guest access to the same resources
- [ ] **Admin tools** (`tests/admin/tools/`) — find & replace, file manager, content schema
- [ ] **File management** (`tests/files/`) — library upload, CDN file serving, robots.txt
- [ ] **Email queue visibility** (`tests/email/`) — queue populates, template renders, unsubscribe works

### Phase 4 — Advanced and Payments

- [ ] **Authentication expansion** — password recovery, login-by-email OTP
- [ ] **Performance baselines** (`tests/performance/`) — page load thresholds, cache effectiveness
- [ ] **Payment flow tests** (when ecommerce addon is under test) — with site-setting restore
- [ ] **Visual regression** — screenshot comparison for critical admin and public pages
- [ ] **CI integration** — GitHub Actions workflow: deploy to staging, run Playwright, report
