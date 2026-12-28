# Cache Performance Test Plan — test.sitefpo.com

**Date:** 2026-12-27
**Branch:** `performance-analysis`
**Target:** `source/iisDefaultSite` (ASP.NET Framework 4.8 on IIS)
**Staging site:** test.sitefpo.com (isolated)

## Background

The performance build introduced four changes: shared Redis connection pool, request-scoped L1 cache, render profiler, and anonymous page cache. Redis has never been successfully enabled in production because earlier testing showed it was slower than the in-process local memory cache. The new L1 cache and shared connection pool are designed to close that gap, but need to be proven with measurements.

After installing the build, initial page hits are slightly slower. The root cause is the shared Redis connection pool creating the `ConnectionMultiplexer` lazily — the first web request pays the full TCP connect cost.

This plan uses a controlled measurement approach: baseline first, then change one variable at a time and re-measure.

---

## Phase 1: Enable Profiler & Baseline with Local Cache

**Goal:** Establish performance numbers with the current local-only cache configuration.

**Current config:** `enableLocalMemoryCache: true`, `enableRemoteCache: false` (in-process memory cache only).

### Step 1a: Enable the render profiler

On the staging server, edit `D:\Contensive\config.json`, add or set:

```json
"enableRenderProfiler": true
```

Leave all cache settings unchanged. Recycle the IIS app pool (or `iisreset`).

### Step 1b: Verify profiler output

Two output channels:

1. **HTML comment** — view page source as an authenticated admin user. Look for:
   ```
   <!-- renderProfile renderMs=... sql=... cache l1=... remote=... redisConnectMs=... cold=... -->
   ```

2. **NLog log file** — one JSON line per request written to `D:\Contensive\Logs\{date}.log`. The logger `Contensive.RenderProfile` is already configured in `NLog.config`.

### Step 1c: Collect local-cache baseline

Test sequence (repeat at least 3 full cycles):

| Step | Action | What to record |
|------|--------|----------------|
| 1 | Recycle app pool | (forces cold start — clears in-process memory) |
| 2 | Hit 1 (cold) — first request after recycle | `totalMs`, `renderMs`, `sql.count`, `sql.ms`, `cold`, `rebuilds`, `l1` hits/misses, `remote` hits/misses, `memory` hits/misses, `redisConnectMs` |
| 3 | Hit 2 (warm, same session) — same page | same fields |
| 4 | Hit 3 (warm, new session) — clear cookies, same page | same fields |

**Expected results:**
- `remote` = 0/0 (Redis disabled)
- `redisConnectMs` = 0
- `memory` tier shows hits on warm requests
- `cold=true` with `rebuilds` listing cache structures rebuilt from DB on first hit
- Every recycle clears everything (in-process only)

---

## Phase 2: Turn on Redis & Compare

**Goal:** Determine if Redis + L1 + shared connection pool is competitive with local-only cache.

### Step 2a: Enable Redis

On the staging server, update `D:\Contensive\config.json`:

```json
"enableRemoteCache": true,
"enableSharedRedisConnection": true,
"enableRequestScopedCache": true,
"awsElastiCacheConfigurationEndpoint": "<the endpoint>"
```

Recycle the app pool.

### Step 2b: Collect Redis baseline

Same test sequence as Phase 1 (recycle, cold hit, warm hits, repeat 3x).

**Expected differences vs local-only:**
- `redisConnectMs` — significant on the first cold hit (shared connection created lazily)
- `remote` tier — shows hits on warm requests (cache survives app pool recycles)
- `l1` tier — shows hits within a single request (request-scoped L1 fronting Redis)
- **Second recycle cold hit** — if Redis retained cache from the first cycle, structures should NOT need full rebuild from DB. This is the key advantage over local-only

### Step 2c: Compare results

| Metric | Local Only | Redis | Notes |
|--------|-----------|-------|-------|
| Cold hit `totalMs` | | | Redis cold hit includes `redisConnectMs` overhead |
| Warm hit `totalMs` | | | Should be similar or better with L1 |
| `sql.count` on cold hit | | | Redis should have fewer if cache survived recycle |
| `sql.count` on warm hit | | | Should be similar |
| Cold hit after 2nd recycle | rebuilds all | fewer rebuilds? | Redis retains cache across recycles |
| `redisConnectMs` cold | 0 | ? | One-time cost per process |
| `redisConnectMs` warm | 0 | ~0 | Shared connection already established |

### Decision gate

- If Redis warm-hit `totalMs` is comparable to local-only warm-hit `totalMs`, **and** Redis shows the benefit of surviving recycles (fewer rebuilds, fewer SQL queries on subsequent cold starts) → proceed to Phase 3.
- If Redis warm hits are consistently slower → stop and investigate before proceeding.

---

## Phase 3: Apply Redis Warmup Fix (code changes)

**Goal:** Eliminate the Redis cold-start penalty on the first web request by warming the connection at IIS Application_Start.

### Root cause

`SharedRedisConnectionPool` creates the `ConnectionMultiplexer` lazily on the first `get()` call. The first web request pays the full TCP connect + AUTH cost (typically 50-200ms, up to 5000ms timeout). Before the shared pool, each request created its own connection spreading the cost evenly.

### Change 1: `source/Processor/Views/CPClass.cs`

Add a public static warmup method:

```csharp
/// <summary>
/// Warm the shared Redis connection pool so the first request does not pay the connect cost.
/// Safe to call more than once. Does nothing if the endpoint is empty.
/// </summary>
public static void warmupRedisConnection(string endpoint) {
    if (string.IsNullOrEmpty(endpoint)) { return; }
    Controllers.SharedRedisConnectionPool.shared.get(endpoint);
}
```

**Why:** `SharedRedisConnectionPool` is `internal` to the Processor assembly. `iisDefaultSite` references Processor as a NuGet package. `CPClass` is the public facade. This does not break CPBase binary compatibility (new static method on `CPClass` in Processor, not on `CPBaseClass`).

### Change 2: `source/iisDefaultSite/Global.asax.cs`

Inside `Application_Start`, after the route map load and before `PreRouteSecurityFilter.Initialize`, add:

```csharp
//
// -- warm the shared Redis connection so the first request does not pay the connect cost
if (cp.core.serverConfig.enableRemoteCache
    && cp.core.serverConfig.enableSharedRedisConnection
    && !string.IsNullOrEmpty(cp.core.serverConfig.awsElastiCacheConfigurationEndpoint)) {
    try {
        CPClass.warmupRedisConnection(cp.core.serverConfig.awsElastiCacheConfigurationEndpoint);
        LogController.logShortLine($"Global.asax, Application_Start, Redis shared connection warmed [{ConfigurationClass.getAppName()}]", Contensive.BaseClasses.CPLogBaseClass.LogLevel.Info);
    } catch (Exception warmupEx) {
        LogController.logShortLine($"Global.asax, Application_Start, Redis warmup failed (will retry on first request) [{ConfigurationClass.getAppName()}], ex [{warmupEx.Message}]", Contensive.BaseClasses.CPLogBaseClass.LogLevel.Warn);
    }
}
```

**Safety notes:**
- `SharedRedisConnectionPool.shared` is a process-wide static singleton — same instance used by all later `CacheController` constructors
- `get()` is idempotent — resolved `Lazy<ConnectionMultiplexer>` returns instantly on subsequent calls
- If it fails, back-off kicks in and the first request falls back gracefully (same as today)
- The `using` block disposes the temporary `CPClass` but NOT the shared multiplexer (the pool owns it)

### Build & test

```
dotnet build source/Processor/Processor.csproj
dotnet build source/iisDefaultSite/iisDefaultSite.csproj
dotnet test source/ProcessorTests/ProcessorTests.csproj
```

No test changes needed — the warmup is optional and pool behavior is unchanged.

---

## Phase 4: Re-measure After Warmup Fix

**Goal:** Confirm the cold-start penalty is eliminated.

Deploy updated Processor NuGet + iisDefaultSite to test.sitefpo.com. Same test sequence (recycle → cold hit → warm hits → repeat 3x).

| Metric | Redis (no warmup) | Redis (with warmup) | Expected |
|--------|--------------------|----------------------|----------|
| Cold hit `redisConnectMs` | high (50-200ms) | ~0ms | Connect moved to Application_Start |
| Cold hit `totalMs` | ? | ? | Should improve by ~redisConnectMs |
| Warm hit `totalMs` | ? | ? | Unchanged |
| Startup log | — | "Redis shared connection warmed" | Confirms warmup ran |

---

## Summary of config.json changes by phase

| Phase | `enableRenderProfiler` | `enableRemoteCache` | `enableSharedRedisConnection` | `enableRequestScopedCache` | Code changes |
|-------|------------------------|---------------------|-------------------------------|----------------------------|-------------|
| 1 | `true` | `false` | (default) | (default) | None |
| 2 | `true` | `true` | `true` | `true` | None |
| 3-4 | `true` | `true` | `true` | `true` | CPClass.warmupRedisConnection + Global.asax.cs warmup call |

## Key files reference

| File | Role |
|------|------|
| `source/Processor/Controllers/SharedRedisConnectionPool.cs` | Process-wide Redis connection pool (internal) |
| `source/Processor/Controllers/RequestScopedCache.cs` | Per-request L1 cache in front of Redis |
| `source/Processor/Controllers/RenderProfilerController.cs` | Per-request profiler (SQL, cache tiers, addon timing) |
| `source/Processor/Controllers/CacheController.cs` | Main cache orchestrator (constructor lines 205-274) |
| `source/Processor/Views/CPClass.cs` | Public facade for Processor |
| `source/iisDefaultSite/Global.asax.cs` | IIS application startup |
| `source/Processor/Models/Domain/ServerConfigModel.cs` | Config flags and defaults |
| `source/iisDefaultSite/NLog.config` | Log routing for RenderProfile logger |
