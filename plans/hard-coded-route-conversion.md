# Conversion Plan: Remaining Hard-Coded Routes to Addon Endpoints

## What remains

Three categories of hard-coded request handling in `source/Processor/Controllers/RouteController.cs`:

### A. Method routes (`?method=`) -- lines 502-606

| Route | Handler | Callers |
|---|---|---|
| `?method=logout` | `ProcessLogoutMethodClass` + inline redirect | Admin nav links, logout button form, access denied layout |
| `?method=logoutlogin` | `ProcessLogoutLoginMethodClass` | Needs verification |
| `?method=login` | LoginPage addon (GUID) + pre-auth redirect | Block messages, login button form, password reset layout |
| `?method=logindefault` | LoginPage addon (GUID) + pre-auth redirect | Needs verification |
| `?method=loginbyemailotp` | LoginPage addon (GUID) + pre-auth redirect | Needs verification |

### B. Auth form types -- used in `AuthWorkflowController.cs:82-215`

| Constant | Value | Purpose |
|---|---|---|
| `FormTypeLogin` | "login" | Username/password login |
| `FormTypePasswordRecovery` | "lk0q56am09" | Password reset request |
| `FormTypeLoginByEmailOtpRequest` | "otpEmailReq01" | Request OTP email |
| `FormTypeLoginByEmailOtpVerify` | "otpEmailVfy01" | Verify OTP code |
| `FormTypeLoginByEmailOtpResend` | "otpEmailRsn01" | Resend OTP |
| `FormTypeLoginByEmailOtpCancel` | "otpEmailCnl01" | Cancel OTP flow |

These are not part of the routing pipeline. They're read directly by `AuthWorkflowController.processAuthForm()` which is called from within the LoginPage addon itself. They're internal to the auth flow.

### C. Email tracking -- lines 169-185

| Flag | Value | Handler |
|---|---|---|
| `rnEmailOpenFlag` | "eof9as88" | `OpenEmailClass` |
| `rnEmailClickFlag` | "ecf34Msi" | `ClickEmailClass` |
| `rnEmailBlockRecipientEmail` | "9dq8Nh61" | `BlockEmailClass` |

---

## Phase 1: Simple method routes (logout, logoutlogin)

These handler classes already inherit `AddonBaseClass`. Each conversion:

1. Register the addon in the collection XML with `<RemoteMethod>Yes</RemoteMethod>` and a route name matching the current method value
2. Move any inline logic from the RouteController case into the addon's `Execute` method:
   - **logout**: the post-execute redirect logic (lines 517-520) moves into `ProcessLogoutMethodClass`
   - **logoutlogin**: already self-contained, just needs the XML registration
3. Set `noFollow = true` inside each addon (currently set globally by `tryExecuteMethodRoute`)
4. Remove the case from the switch
5. Update callers:
   - `?method=logout` appears in `AdminSiteViewModel.cs` (lines 451, 533, 785), `Layout_AccessDenied.html`, and `LogoutButtonFormHtml.txt` -- change to `/logout`
6. Remove the constant from `Constants.cs`

## Phase 2: Login method routes (login, logindefault, loginbyemailotp)

These three cases all delegate to the same LoginPage addon (by GUID) with shared pre-auth redirect logic. They differ only in the `"Force Default Login"` argument. Converting them:

1. Move the pre-auth redirect check and `noFollow` into the LoginPage addon's Execute method (it already receives the `method` query parameter and can branch on it)
2. Register the LoginPage addon as a remote method (it already has a GUID and collection entry -- add `<RemoteMethod>Yes</RemoteMethod>` and set its name to `login`)
3. Support the variants via query string (e.g., `/login?mode=default`, `/login?mode=otp`) or as separate remote method addons
4. Remove all three cases from the switch
5. Update callers:
   - `?method=login` appears in `blockMessageDefault` (Constants.cs), `PageManagerController.cs` (lines 783, 854, 1224), `Layout_PasswordResetSent.html`, and `LoginButtonFormHtml.txt` -- change to `/login`
6. Remove `tryExecuteMethodRoute` entirely (it will be empty)
7. Remove `RequestNameHardCodedPage` and all `HardCodedPage*` constants

## Phase 3: Auth form types

The 6 `FormType*` constants (`FormTypeLogin`, `FormTypePasswordRecovery`, `FormTypeLoginByEmailOtpRequest/Verify/Resend/Cancel`) are **not part of the routing pipeline**. They're used internally by `AuthWorkflowController` as hidden form field values within the login addon's own HTML output. The login form posts back to itself and `AuthWorkflowController` reads the `type` field to determine which step to process.

These don't need route conversion. They can be:
- Left as-is (they're internal to the auth addon, not routing magic strings)
- Or moved into `AuthWorkflowController` as private constants (since they're not used elsewhere)

This is a cleanup task, not a routing conversion.

## Phase 4: Email tracking

The three email tracking flags intercept early in the routing pipeline. The handler classes already inherit `AddonBaseClass`. Converting them:

1. Register `OpenEmailClass`, `ClickEmailClass`, `BlockEmailClass` as remote method addons at routes like `email-open`, `email-click`, `email-block`
2. Update the email rendering code that generates tracking URLs (in email templates and the email send pipeline) to use the new paths with standard query parameters instead of obfuscated ones
3. Remove the query parameter interception from `executeRoute` (lines 169-185)
4. Remove the `rnEmail*` constants

**Complication**: Every email already sent with the old URL format (`?eof9as88=123`) would break. This phase needs a migration period where both old and new URL formats are supported, or the old format remains as a fallback until old emails expire.

## Cleanup (after all phases)

- Delete `tryExecuteMethodRoute` method
- Remove `RequestNameHardCodedPage` ("method") constant
- Remove all `HardCodedPage*` constants
- Remove old comment blocks referencing these systems
- Move `FormType*` auth constants into `AuthWorkflowController`

## Suggested order

1. **Phase 1** (logout, logoutlogin) -- low risk, self-contained handlers, few callers
2. **Phase 2** (login routes) -- medium risk, shared logic needs careful refactoring, more callers to update
3. **Phase 3** (auth form types) -- low risk, just a constant relocation
4. **Phase 4** (email tracking) -- highest risk due to backwards-compatibility with sent emails

## Already removed

The following were removed as dead/unused code prior to this plan:

**Unused constants (definition only, no references):**
- `FormTypeMyProfile` ("89aLi180j5")
- `FormTypeImageSelector` ("ila9c5s01m")
- `FormTypeAddonSettingsEditor` ("4ed923aFGw9d")
- `FormTypeAddonStyleEditor` ("ar5028jklkfd0s")
- `HardCodedPageNewOrder` ("neworderpage")
- `rnMyProfileTopics` ("profileTopics")
- 5 legacy intercept page constants (kept `LegacyInterceptPageSNResourceLibrary`)

**Dead method routes (handler existed but no caller generated the URL):**
- `?method=siteexplorer` -- `ProcessSiteExplorerMethodClass`
- `?method=exportascii` -- `ProcessExportAsciiMethodClass` + `ExportAsciiController`
- `?method=myprofile` -- constant only, no handler
- `?method=resourcelibrary` -- `ProcessResourceLibraryMethodClass` + `OpenResourceLibrary()` JS function + `LegacyInterceptPageSNResourceLibrary`
- `?method=redirect` -- `ProcessRedirectMethodClass`

**Dead form types (form processor existed but no form rendered the hidden type field):**
- `FormTypeSiteStyleEditor` ("fjkq4w8794kdvse") -- `ProcessSiteStyleEditorClass`
- `FormTypeToolsPanel` ("do30a8vl29") -- `processFormToolsPanelClass` + `processFormToolsPanel()` in HtmlController
- `FormTypeHelpBubbleEditor` ("9df019d77sA") -- `processHelpBubbleEditorClass` + `processHelpBubbleEditor()` in HtmlController
- `FormTypeRegister` ("6df38abv00") -- `RegisterController.processRegisterForm()` (replaced by `SubmitCustomBlockingRegistrationForm` remote method addon)

**Infrastructure removed:**
- `processBuiltInForms()` method and its call site (all cases removed)
