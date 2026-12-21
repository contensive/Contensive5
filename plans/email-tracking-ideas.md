# Email Tracking — Remote Method Conversion Ideas

## Current State

Three email querystring intercepts in `RouteController.cs` (lines 170-189):

| Signal | Querystring Key | Handler | Behavior |
|--------|----------------|---------|----------|
| **Unsubscribe** | `9dq8Nh61={email}` | `BlockEmailClass` | **Already converted** to `/emailUnsubscribe?token={encrypted}` |
| **Open tracking** | `eof9as88={dropId}&emi8s9Kj={personId}` | `OpenEmailClass` | Logs open, redirects to spacer.gif |
| **Click tracking** | `ecf34Msi={dropId}&emi8s9Kj={personId}` | `ClickEmailClass` | Logs click, continues to destination page |

There is also a CSS open-tracking variant using key `8aa41pM3` (controlled by site property `GroupEmailOpenTriggerMethod`), which is generated in `getEmailClickLink()` but has no handler in RouteController.

## Open Tracking — Convert to Remote Method

### Endpoint: `opentrack.gif`

Using `.gif` as part of the endpoint name makes it look like a normal image request to email clients, reducing the chance of being stripped by aggressive email filters.

### Token payload

Encrypt `{emailDropId}\t{personId}` with `SecurityController.encryptTwoWay()`. Single token replaces two plain-text querystring IDs.

URL: `https://example.com/opentrack.gif?token={encrypted}`

### Addon class: `EmailOpenTrackClass`

**New file:** `source/Processor/Addons/Email/EmailOpenTrack.cs`

- Decrypt token, parse drop ID and person ID
- Log open event (same as current `OpenEmailClass`)
- Redirect to `spacer.gif` via `core.webServer.redirect()` (current behavior)

Note: `Execute` returns `object` which is `.ToString()`'d through the response pipeline, so returning raw GIF bytes isn't feasible with the current architecture. The redirect is the established pattern.

### Link generation update

**File:** `source/Processor/Controllers/EmailController.cs` — `getEmailClickLink()` (line 1952)

Both the `<img>` and `<link rel="stylesheet">` variants would use the same endpoint:
```
<img src="domain/opentrack.gif?token={encrypted}">
<link href="domain/opentrack.gif?token={encrypted}">
```

Add protocol-prefix guard (same fix applied to unsubscribe link).

### Legacy stub

**File:** `source/Processor/Controllers/RouteController.cs` (line 171)

Keep existing `rnEmailOpenFlag` handler as a legacy stub that encrypts the plain-text IDs into a token and calls `EmailOpenTrackClass` directly. Add same stub for `rnEmailOpenCssFlag`. Both marked: can be deleted after 2/1/2027.

### Collection XML

**File:** `source/Processor/aoBase51.xml`

```xml
<Addon Name="opentrack.gif" Guid="{generate-at-implementation-time}" Type="Add-on">
    <DotNetClass><![CDATA[Contensive.Processor.Addons.Primitives.EmailOpenTrackClass]]></DotNetClass>
    <RemoteMethod>Yes</RemoteMethod>
</Addon>
```

## Click Tracking — Keep As-Is

The click handler is fundamentally different: the tracking querystring (`ecf34Msi=dropId&emi8s9Kj=personId`) is appended to every `<a href>` in the email body by `ContentRenderController.renderContent_ACTags_AnchorTags()`. The user clicks the actual destination URL (e.g. `/about-us?ecf34Msi=5&emi8s9Kj=12`), RouteController detects the params, logs the click, then continues rendering the destination page.

Converting this to a remote method would require a redirect-through architecture (`/emailClick?token=xyz&redirect=encodedUrl`), which changes the link rewriting pipeline and adds a redirect hop. Not worth the change.

## Files That Would Change

| File | Action |
|------|--------|
| `source/Processor/Addons/Email/EmailOpenTrack.cs` | New |
| `source/Processor/aoBase51.xml` | Add addon registration |
| `source/Processor/Controllers/EmailController.cs` | Update `getEmailClickLink()` |
| `source/Processor/Controllers/RouteController.cs` | Legacy stubs for open/CSS |
