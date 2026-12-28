# Performance Updates -- December 2026

This document reviews the performance work currently on `main`, originating from the previous dev branch. The work is tracked under **job 20261126-contensive-render-speed** and covers three workstreams: a render profiler, Redis cache connection improvements (including a request-scoped L1 cache), and an anonymous page caching scheme.

## Summary

| Workstream | Implementation | Tests | Default State | Production Readiness |
|------------|---------------|-------|---------------|---------------------|
| Render Profiler | Complete (392 LOC) | Complete (432 LOC) | Off (`enableRenderProfiler=false`) | Ready -- opt-in diagnostic |
| Shared Redis Connection Pool | Complete (194 LOC) | Complete (281 LOC) | On (`enableSharedRedisConnection=true`) | Ready -- active by default |
| Request-Scoped L1 Cache | Complete (223 LOC) | Complete (564 LOC) | On (`enableRequestScopedCache=true`) | Ready -- active by default |
| Anonymous Page Cache | Complete (1,533 LOC) | Complete (2,980 LOC) | Off (`Page Cache Mode=off`) | In validation -- needs observe-mode data and addon flagging before mode=on |

Total new code: approximately 2,342 lines of implementation and 4,257 lines of tests. All config flags have kill-switch defaults. No TODO or FIXME markers were found in any of the files.

---

## 1. Render Profiler

### Overview

The profiler is a fully implemented, opt-in diagnostic tool controlled by `serverConfig.enableRenderProfiler` (default `false`). When enabled, one `RenderProfilerController` instance is created per web request. When disabled, `core.profiler` is `null` and every hook costs one null check -- zero overhead.

### Key files

| File | Lines | Role |
|------|-------|------|
| `source/Processor/Controllers/RenderProfilerController.cs` | 392 | Profiler implementation |
| `source/ProcessorTests/UnitTests/Cache/RenderProfilerTests.cs` | 432 | Unit tests |

### What it tracks

- **SQL**: query count, total time, slowest query
- **Cache reads/writes**: counts and times across all four tiers (L1 request-scoped, Remote/Redis, LocalMemory, LocalFile)
- **L1 cache metrics**: entries, cap clears, skips, negative entries (cached Redis misses)
- **Redis connect time**: time spent obtaining or creating the multiplexer
- **Dependency checks and global invalidation reads**
- **Per-addon timing**: inclusive and exclusive times using a call-stack model (`addonEnter`/`addonExit`)
- **Cold detection**: names of cache structures rebuilt during the request
- **Page cache outcome**: hit, stored, not-stored, would-store (when page cache is active)

### Output

1. **HTML comment** -- appended after minification, visible only to authenticated admins (`source/Processor/Controllers/Addon/AddonController.cs:776-784`). Contains render time, SQL stats, cache tier stats, and the top 15 addons by exclusive time. All text is sanitized through an allow-list regex to prevent injection.

2. **Structured JSON log line** -- written to the `Contensive.RenderProfile` NLog logger at Info level. Contains version, path, page id, anonymous flag, cache mode, all counters, and the top 25 addons. Route an NLog rule for this logger to a file or sink of choice.

### Thread safety

Counters are updated with `Interlocked` operations to handle async SQL running on thread-pool threads. Addon timing uses a `lock`-guarded stack. A `closed` flag (set atomically after `writeLog`) prevents late records from corrupting the output.

### Configuration

Set in `config.json` at the server level:

```json
{
  "enableRenderProfiler": false
}
```

NLog rule example:

```xml
<logger name="Contensive.RenderProfile" minlevel="Info" writeTo="profileFile" final="true" />
```

---

## 2. Redis Cache Server Handling

### 2.1 Shared Redis Connection Pool

#### Problem

Before this work, every `CacheController` (one per web request or task core) opened its own `ConnectionMultiplexer` and closed it at dispose. StackExchange.Redis is designed for one multiplexer per process; creating one per request added connect latency and socket churn.

#### Solution

`SharedRedisConnectionPool` maintains one `ConnectionMultiplexer` per endpoint per process, created lazily and never disposed by a `CacheController`.

#### Key file

| File | Lines | Role |
|------|-------|------|
| `source/Processor/Controllers/SharedRedisConnectionPool.cs` | 194 | Connection pool |
| `source/ProcessorTests/UnitTests/Cache/SharedRedisConnectionTests.cs` | 281 | Unit and integration tests |

#### Design

- **Lazy initialization** (`ConcurrentDictionary<string, Lazy<ConnectionMultiplexer>>` with `ExecutionAndPublication`). Concurrent first requests wait for one connect.
- **Back-off on failure**: a failed connect removes the faulted `Lazy` and sets a 10-second retry timestamp. During back-off, `get()` returns `null` immediately -- no connect delay added to the request.
- **FailFast backlog policy**: while Redis is down, commands fail at once instead of queuing until the sync timeout. A page with many cache reads does not hang.
- **Connection options**: `AbortOnConnectFail=false`, `ConnectTimeout=5000ms`.
- **Reconnection after outage**: when `ConnectionRestored` fires, a generation counter increments. The next `CacheController` per app calls `invalidateAll` once to flush entries that may have gone stale during the outage. The `takeInvalidateAllPending` method ensures exactly one invalidation per app per restore, even across concurrent requests.
- **AppDomain shutdown**: `DomainUnload` handler closes all multiplexers (net48 IIS domain restart without a process recycle). Process exit is left to the OS intentionally -- closing early would make work still running at shutdown skip Redis writes.

#### Configuration

```json
{
  "enableSharedRedisConnection": true
}
```

Set to `false` to revert to per-instance connections (legacy behaviour).

### 2.2 CacheController Redis Path

The `CacheController` constructor (`source/Processor/Controllers/CacheController.cs:205-274`) has two paths:

1. **Shared connection** (`enableSharedRedisConnection=true`): gets the multiplexer from the pool, checks `IsConnected`, and falls back gracefully with logging.
2. **Per-instance connection** (legacy): opens/closes its own multiplexer per core lifetime. Kept for backward compatibility and as a kill-switch fallback.

Error handling throughout the cache read/write methods catches exceptions and falls back to local tiers with logging. Cache writes use `CommandFlags.FireAndForget` so a failed Redis write does not block the response.

### 2.3 Request-Scoped L1 Cache

#### Problem

A single web request can read the same cache key many times (e.g. the same addon model loaded by multiple callers). Each read was a Redis round-trip.

#### Solution

`RequestScopedCache` is a per-request in-memory dictionary in front of the Redis tier. It is active only when Redis is connected, the core serves a web request, and `enableRequestScopedCache` is `true` (default). Background/task cores are excluded (long-lived, would become stale).

#### Key file

| File | Lines | Role |
|------|-------|------|
| `source/Processor/Controllers/RequestScopedCache.cs` | 223 | L1 cache |
| `source/ProcessorTests/UnitTests/Cache/RequestScopedCacheTests.cs` | 564 | Unit and integration tests |

#### Design

- **Consistency rule**: within one request, reads see Redis as it was when each key was first read, plus every write this core made. Writes by other processes during the request are not seen once the key is in L1.
- **Write-through**: every write made through the owning `CacheController` calls `setFromWrite` so a later read in the same request never returns a value older than this core's own write.
- **Lazy deserialization**: a remote-read entry stores the already-deserialized `CacheDocumentClass` and drops the JSON. A write-through entry stores only the JSON; the first read deserializes it and drops the JSON. This avoids doubling memory.
- **Negative entries**: when Redis returns null for a key, L1 stores a miss marker so the next read in the same request does not round-trip again.
- **Memory bounds**: 5,000 entries max, 256 KB max per entry, 4 MB total budget. Reaching any limit clears all entries before the add (always safe -- a cleared key is read from Redis again).
- **Thread safety**: every operation takes a lock. A web core is normally single-threaded, but addons may start threads with the same `cp`.

#### Configuration

```json
{
  "enableRequestScopedCache": true
}
```

### 2.4 Multi-Tier Cache Architecture

The full cache hierarchy after this work:

```
L1  Request-Scoped (per request, in-memory)
 |  miss or L1 inactive
L2  Remote / Redis (shared across all servers)
 |  connection failed, back-off, or Redis down
L3  Local Memory (CLR MemoryCache, per process)
 |  miss or not enabled
L4  Local File (filesystem, per server)
 |  miss or not enabled
 v
Cache miss -- application regenerates data
```

Each read walks the tiers top-down. Each write goes to Redis and L1 (write-through), and optionally to the local tiers. If Redis is unavailable, the request falls back to L3/L4 with logging. The profiler records hit/miss/time at every tier.

---

## 3. Anonymous Page Cache

### Overview

The page cache stores fully rendered HTML for anonymous visitors so that repeat requests for the same page skip addon execution, database queries, and template rendering entirely. It is architecturally complete with extensive test coverage, but ships with the default mode **off** and includes an **observe** mode for validation before enabling.

### Key files

| File | Lines | Role |
|------|-------|------|
| `source/Processor/Controllers/PageCacheController.cs` | 506 | Orchestrator: reads core state, calls Policy and Engine |
| `source/Processor/Controllers/PageCachePolicy.cs` | 527 | Pure rules: eligibility, store decisions, key generation |
| `source/Processor/Controllers/PageCacheEngine.cs` | 308 | Mechanics: lookup, store, epoch, injection |
| `source/Processor/Controllers/PageCacheObserveAggregator.cs` | 192 | Observe-mode aggregated reporting |
| `source/ProcessorTests/UnitTests/PageCache/PageCacheEngineTests.cs` | 406 | Engine tests |
| `source/ProcessorTests/UnitTests/PageCache/PageCachePolicyTests.cs` | 1,001 | Policy tests |
| `source/ProcessorTests/UnitTests/PageCache/PageCacheIntegrationTests.cs` | 974 | Integration tests |
| `source/ProcessorTests/UnitTests/PageCache/PageCacheObserveAggregatorTests.cs` | 158 | Aggregator tests |
| `source/ProcessorTests/UnitTests/PageCache/PageCacheErrorCounterTests.cs` | 248 | Error handling tests |
| `source/ProcessorTests/UnitTests/PageCache/PageCacheFieldsTests.cs` | 193 | Field-level tests |

### Three modes

Controlled by site property `Page Cache Mode`:

| Mode | Behaviour |
|------|-----------|
| **off** (default) | No cost beyond reading the site property. |
| **observe** | Arms all detectors, logs what *would* happen (would-store, would-serve, would-not-store with reasons and addon names), but never serves or stores cached pages. Epoch bumps still fire. |
| **on** | Full page caching: lookup, serve on hit, store on eligible miss, epoch invalidation. |

### Request pipeline integration

1. **Lookup point** (`RouteController.executeRoute`, after the staging gate): `PageCacheController.tryLookup()` checks eligibility. On a hit (mode=on), the stored HTML + response headers are replayed immediately with no addon execution. On a miss, header/server-variable doc properties are stripped (B1) and detectors are armed.

2. **Store point** (after the Page Manager default route renders): `PageCacheController.afterRender()` evaluates the store decision. If all detectors pass and the response meets the rules, the entry is stored. The per-visit cookie test is injected into the response but not into the stored entry.

3. **Epoch invalidation** (`CoreController.dispose`, end of request): `PageCacheController.onRequestEnd()` bumps the epoch if the request was from an authenticated content manager, or if a bump was explicitly requested. All entries stored before the epoch are invalid.

### Cache key

```
pagecache/v1/{scheme}/{host}/{path}/m{0|1}
```

Components: protocol, lowercase host, original-case path, mobile flag. No query string in the key -- requests with unknown query parameters are not eligible.

### Eligibility rules (default-deny)

A request must pass all of these to be eligible for a cache lookup:

- GET method, no form posts, no file uploads, no Authorization header
- Not an admin route, remote method, or link forward
- No staging gate active, no site-wide anonymous user response configured
- Domain is not the wildcard (`*`)
- No URL fragment (`#`)
- Query keys must be absent or in the allowlist (default: `utm_source`, `utm_medium`, `utm_campaign`, `utm_term`, `utm_content`, `gclid`, `fbclid`, `msclkid`)
- Cookies must be session cookies or match allowlisted prefixes (default: `_ga`, `_gid`, `_gcl_`, `_fbp`, `_clck`, `_clsk`, `ASP.NET_SessionId`)

A render must pass all of these to be stored:

- Anonymous visitor only (not authenticated, not admin, not developer, no debug flag)
- Document still processing (no early abort), no redirect, no user errors
- Route addon is the Page Manager
- Response status 200, content type `text/html`, body contains `</body>`
- Size within limit (site property `Page Cache Max Kb`, default 512 KB)
- Request host matches domain exactly, default port
- No page in the chain has `blockContent`, `blockPage`, `blockPageCache`, triggers, or contact member
- Every addon executed during the render is flagged `pageCacheSafe`

### Safety mechanisms

| ID | Rule |
|----|------|
| B1 | Header and server-variable doc properties stripped before the render, so the cached page never depends on per-user headers. |
| S0 C5 | Entry is immutable after creation (`PageCacheEntry` is a sealed class with readonly properties). |
| S0 C8 | Redis must be connected for the request; if not, page cache is skipped. |
| D8 | Local memory or file cache tier with remote cache refuses mode=on (different servers could serve different cached versions). Observe mode is not refused. |
| S0 C10 | Epoch bumps on editor saves, `invalidateAll`, clipboard paste. |
| S0 C15 | Global invalidation date read failure makes the cache store throw, which the engine turns into a miss (fail closed). |
| M4 | Epoch straddling: the entry stores the epoch read at lookup, not at store. A render that straddles an epoch bump misses on the next lookup. |
| M5 | Any exception during lookup or store is a miss/no-store -- every public method has its own try/catch. |
| Step 8 | Cookie test script injected per-response (before `</body>`), never stored in the entry. |

### Epoch invalidation

The epoch is a GUID stored at cache key `pagecache/epoch`. Bumping it writes a new GUID; every stored entry whose epoch field does not match the current value is a miss. This is clock-independent -- all servers see the new epoch on their next read.

Epoch bumps are triggered by:

- Authenticated content manager making a non-GET request
- Admin-route or remote-method requests from authenticated users
- Explicit bump (`requestEpochBump`, e.g. clipboard paste)
- `CacheController.invalidateAll` (collection installs, build, metadata changes, `cp.Cache.ClearAll`)
- Admin tool "Clear Page Cache" (bumps even in mode=off, so entries from an earlier on period are not served if mode is switched on again)

### Observe mode

Observe mode is the recommended first step before enabling page caching on a site. It arms all the same detectors as mode=on but never serves or stores entries. Instead, it logs aggregated decisions to the `Contensive.PageCache` NLog logger:

- **would-store**: the render passed all rules and would have been cached
- **would-serve**: a subsequent request for a key already counted as would-store (within TTL) -- simulated hit
- **would-not-store**: the render failed one or more rules, with the reasons and the names of addons that are not flagged `pageCacheSafe`
- **not-eligible**: the request itself was not eligible (with the reason)

The aggregator groups decisions by scope/page/decision/reason and flushes every 1,000 requests or 5 minutes. This keeps the log volume manageable while giving clear visibility into what would happen.

NLog rule example:

```xml
<logger name="Contensive.PageCache" minlevel="Info" writeTo="pageCacheFile" final="true" />
```

### Configuration

Site properties (configured in admin):

| Property | Default | Purpose |
|----------|---------|---------|
| `Page Cache Mode` | `off` | Mode: off / observe / on |
| `Page Cache Seconds` | 300 | TTL in seconds |
| `Page Cache Max Kb` | 512 | Max entry size in KB |
| `Page Cache Ignore Query Keys` | `utm_source,utm_medium,...` | Allowlisted query string keys |
| `Page Cache Ignore Cookies` | `_ga,_gid,_gcl_,...` | Allowlisted cookie name prefixes |

Server config constraint (D8): `enableLocalMemoryCache` and `enableLocalFileCache` must both be `false` when `enableRemoteCache` is `true` for mode=on to be accepted. Observe mode is not affected.

### Remaining work before enabling mode=on

1. **Enable observe mode** on a production site and collect logs.
2. **Review the observe logs** to identify which addons appear in would-not-store decisions.
3. **Flag addons as `pageCacheSafe`** where appropriate (the addon's `pageCacheSafe` field in the admin or collection XML).
4. **Review page-level blocks** (`blockPageCache` on specific pages that should never be cached).
5. **Switch to mode=on** once the observe data shows acceptable hit rates and no unexpected blocks.

---

## 4. Server Configuration Reference

All three workstreams are controlled by `config.json` properties at the server level. These are in `ServerConfigModel` (`source/Processor/Models/Domain/ServerConfigModel.cs`):

| Property | Default | Description |
|----------|---------|-------------|
| `enableRenderProfiler` | `false` | Per-request profiling (HTML comment + JSON log) |
| `enableSharedRedisConnection` | `true` | One Redis multiplexer per process per endpoint |
| `enableRequestScopedCache` | `true` | Per-request L1 cache in front of Redis (web requests only) |
| `enableRemoteCache` | varies | Master switch for Redis cache tier |
| `enableLocalMemoryCache` | varies | CLR MemoryCache tier |
| `enableLocalFileCache` | varies | Filesystem cache tier |
| `awsElastiCacheConfigurationEndpoint` | `""` | Redis endpoint (host:port, may include password) |

The page cache mode is a **site property** (per-app), not a server config property.

---

## 5. File Inventory

### Implementation (source/Processor/Controllers/)

| File | Lines | Workstream |
|------|-------|------------|
| `RenderProfilerController.cs` | 392 | Profiler |
| `SharedRedisConnectionPool.cs` | 194 | Redis |
| `RequestScopedCache.cs` | 223 | Redis / L1 |
| `PageCacheController.cs` | 506 | Page Cache |
| `PageCacheEngine.cs` | 308 | Page Cache |
| `PageCachePolicy.cs` | 527 | Page Cache |
| `PageCacheObserveAggregator.cs` | 192 | Page Cache |

### Tests (source/ProcessorTests/UnitTests/)

| File | Lines | Workstream |
|------|-------|------------|
| `Cache/RenderProfilerTests.cs` | 432 | Profiler |
| `Cache/SharedRedisConnectionTests.cs` | 281 | Redis |
| `Cache/RequestScopedCacheTests.cs` | 564 | Redis / L1 |
| `PageCache/PageCacheEngineTests.cs` | 406 | Page Cache |
| `PageCache/PageCachePolicyTests.cs` | 1,001 | Page Cache |
| `PageCache/PageCacheIntegrationTests.cs` | 974 | Page Cache |
| `PageCache/PageCacheObserveAggregatorTests.cs` | 158 | Page Cache |
| `PageCache/PageCacheErrorCounterTests.cs` | 248 | Page Cache |
| `PageCache/PageCacheFieldsTests.cs` | 193 | Page Cache |
| `PageCache/RequestMethodTests.cs` | 114 | Page Cache |
