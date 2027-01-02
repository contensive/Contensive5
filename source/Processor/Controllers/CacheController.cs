
using Contensive.Models.Db;
using Contensive.Exceptions;
using Contensive.Processor.Models.Domain;
using StackExchange.Redis;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Caching;

using static Contensive.Processor.Constants;
using static Contensive.Processor.Controllers.GenericController;
using static Newtonsoft.Json.JsonConvert;
//
namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// Interface to cache systems. Cache objects are saved to dotnet cache, remotecache, filecache. 
    /// 
    ///  **** the best pattern is saving an object with tableKeys as dependencies, and anytime you change a record in a table, invalidate the tablekey
    ///  **** record dependency keys depend on their tabledependency keys. So if you set a record-key, it will flush when the table flushes
    ///  **** avoid using recordKeys as dependencies -- for example if you update all ccmenu records older that a date leaves, you cannot know which records to invalidate - so invalidate the table key
    ///  **** avoid - create an object and think you can set record dependecy keys for the data in includes. Too hard. You have to use table-keys, but understand it may flush frequently.
    ///  **** alternative - do not include dependency keys and set an invalidation date - let everyone know you are using eventual-consistency
    ///  **** alternative - do not include dependency keys and set an invalidation date - let everyone know you are using eventual-consistency
    /// 
    /// Cache Methods
    /// 
    ///   1) primary key -- cache key holding the object.
    ///         -- A key can be any string - a name for the cache
    ///         -- A key can be created in a standard format to represent a record in a database RecordKey()
    ///         -- A key can be created in a standard format to represent a dependency on Any record in a table - use
    ///         -- use createKey() to create a primary key
    ///         -- example: To make a webpage naviation faster: 
    ///             -- create the html from "ccMenu" and "ccMenuPageRules" data tables. Use a primary key like "menu-3-user-12". Set dependent keys for the two table, created with .createTableDependencyKey(tablename)
    ///             -- at the beginning of your method where you create this content, read the primary key. If it is not null, this is your final html
    ///             -- Every place you update any record in either the ccMenu table or the ccMenuPageRules table, call .invalidateTableDependencyKey(tablename)
    ///             -- the admin site automatically calls invalidateTableDependencyKey(tablename) and invalidateRecordKey(...)
    ///             -- do not make cache objects dependent on recordKeys (vs tableKeys) unless you understand everywhere a record key should be invalidated -- for example if you update all ccmenu records older that a date leaves, you cannot know which records to invalidate
    ///         
    ///   2) dependent key -- an optional argument passed to a store() that invalidates the key if it is invalidated
    ///         -- it may hold content that the primary cache depends on. 
    ///                 -- for example a cache of Team may be saved with a dependency key list of people keys. if any people key is invalidated, the team invalidates
    ///         -- TableDependencyKey is invalidated each time a record is saved to the table. primary keys saved with the dependency are then also invalidated
    ///                 -- for example a cache of catalog items set to depend on the tableDependecyKey for items is invalidated if any item is updated.
    ///         -- use createKey() to create a dependency key if the primary key depends on the dependency
    ///         -- use create
    ///                 
    ///    3) pointer key -- a cache entry that holds a primary key (or another pointer key). 
    ///         -- When read, the cache returns the primary value. (primary="ccmembers/id/10", pointer="ccmembers/ccguid/{1234}"
    ///         -- pointer keys are read-only, as the content is saved in the primary key
    ///         -- set a pointer key with storePtr()
    ///         -- use storeRecord() to store the content to the key and all the ptrs
    ///         
    /// Record Keys and Table Dependency Keys
    ///     -- a record key holds the model for the record, and is marked as dependent on the record's table
    ///     -- a table dependency key does not hold data. It is empty, but represents the date/time when any record in the table was last updated. Invalidating it, will cause all recordkey requests to fail.
    ///    1) when you save a cache and include a table-dependency, the cache will invalidae if any record in the table is updated.
    ///    2) if you save a cache and include a record-key as a dependency, the cache will invalid if that key is update. It will also be updated if the table-dependency-key is invalidated.
    ///    3) In the admin site, or within the CS record system, if a record is updated, the record-key is invalidated AND the table-dependency-key
    ///    4) if you update or delete a record and you know the id of the record, update the cache pointed to by the record-key
    ///    5) if you do an update and don't know the record IDs you updated, invalidate the table-dependency-key
    /// 
    /// Cache Data Types
    /// 
    ///    1) object cache -- cache of any unstructured data
    ///         -- use createKey() to generate the key
    ///         -- use store() to store the object to the key
    ///         -- use get() to retrieve the object from the key
    ///         -- use invalidate() to invalidate the key
    ///         -- is invalidated by invalidateAll()
    ///         
    ///    2) record cache -- cache holding one record in a table
    ///         -- use createRecordKey() to generate the key
    ///         -- use createRecordGuidPtrKey() to generate a Ptr Key for the record that will retrieve the record based on the Guid
    ///         -- use createRecordNamePtrKey() to generate a Ptr Key for the record that will retrieve the record based on the Unique Name
    ///         -- use store() to store the object to the key
    ///         -- use get() to rerieve the object from the key
    ///         -- use invalidate() to invalidate the RecordKey, the RecordGuidPtr, or the RecordNamePtr
    ///         -- use invalidateRecordKey() to invalidate the key from the record/table/datasource names
    ///         
    /// Table Dependency Key
    ///         -- any cache object set to depend on this key will invalidate if the save date-time is newer than the table dependency key
    ///         -- saves the date-time when it was invalidated.
    ///         -- the /admin site invalidates this key on changes
    ///         -- models invalidate this key on change
    ///         -- database updates in the application should invalidate the key when a record is changed in a table
    ///         
    /// </summary>
    public class CacheController : IDisposable {
        //
        // ====================================================================================================
        // ----- objects passed in constructor, do not dispose
        /// <summary>
        /// local storage. Do not dispose
        /// </summary>
        private readonly CoreController core;
        //
        // ====================================================================================================
        // ----- objects constructed that must be disposed
        /// <summary>
        /// Redis connection. When redisConnectionIsShared it belongs to SharedRedisConnectionPool and must never be closed or disposed here.
        /// Otherwise (enableSharedRedisConnection=false) it was created by this instance: dispose on close.
        /// </summary>
        private readonly ConnectionMultiplexer redisConnectionGroup;
        //
        /// <summary>
        /// true if redisConnectionGroup is the process-wide shared multiplexer (do not dispose)
        /// </summary>
        private readonly bool redisConnectionIsShared;
        //
        private readonly IDatabase redisDb;
        //
        // ====================================================================================================
        // ----- private instance storage
        /// <summary>
        /// true if cacheClient initialized correctly
        /// </summary>
        public readonly bool remoteCacheInitialized;
        private bool allowCache {
            get {
                if (_allowCache != null) { return (bool)_allowCache; }
                _allowCache = core.serverConfig.enableLocalFileCache || core.serverConfig.enableLocalMemoryCache || core.serverConfig.enableRemoteCache;
                return (bool)_allowCache;
            }
        }
        private bool? _allowCache = null;
        //
        // ====================================================================================================
        // ----- request-scoped L1 (job 20261126-contensive-render-speed, item 2)
        /// <summary>
        /// Request-scoped L1 in front of the remote tier. Created on first use while L1 is active, cleared on invalidateAll and Dispose.
        /// Once created it is kept coherent with every write made through this controller, even if the flag is turned off later.
        /// </summary>
        private RequestScopedCache l1;
        /// <summary>
        /// true after the first cap clear was logged, so the Debug line is written once per core
        /// </summary>
        private bool l1CapClearLogged;
        //
        /// <summary>
        /// L1 is active only when the flag is on, Redis is connected and this core serves a web request. Checked on each access so tests can flip the flag on a live core.
        /// Off for background/task cores (long-lived, would become a stale cache) and for memory-only or file-only modes (nothing to save).
        /// </summary>
        private bool l1Active => remoteCacheInitialized && core.isWebRequest && core.serverConfig.enableRequestScopedCache;
        //
        /// <summary>
        /// Diagnostic and test hook. True if the request-scoped L1 cache is used for reads by this controller right now.
        /// </summary>
        public bool requestScopedCacheActive => l1Active;
        //
        /// <summary>
        /// Diagnostic and test hook. The number of entries in the request-scoped L1 cache (0 if it was never used).
        /// </summary>
        public int requestScopedCacheCount => l1?.count ?? 0;
        //
        // ====================================================================================================
        // ----- shared redis connection (job 20261126-contensive-render-speed, amendment A1)
        /// <summary>
        /// Diagnostic and test hook. The Redis multiplexer used by this controller, or null. Never close or dispose it.
        /// </summary>
        public ConnectionMultiplexer redisConnection => redisConnectionGroup;
        //
        /// <summary>
        /// Diagnostic and test hook. True if this controller uses the process-wide shared Redis multiplexer.
        /// </summary>
        public bool redisConnectionShared => redisConnectionIsShared;
        //
        /// <summary>
        /// Diagnostic and test hook. Number of times the shared pool registered its connection handlers (one per shared multiplexer created in this process).
        /// </summary>
        public static int sharedRedisHandlerRegistrations => SharedRedisConnectionPool.shared.handlerRegistrations;
        //
        /// <summary>
        /// Diagnostic and test hook. Number of endpoints with a shared multiplexer in this process.
        /// </summary>
        public static int sharedRedisConnectionCount => SharedRedisConnectionPool.shared.count;
        //
        // ====================================================================================================
        /// <summary>
        /// return true if the current config cache server is valid
        /// </summary>
        /// <param name="core"></param>
        /// <returns></returns>
        public static bool testConnection(CoreController core) {
            try {
                string cacheEndpoint = core.serverConfig.awsElastiCacheConfigurationEndpoint;
                if (string.IsNullOrEmpty(cacheEndpoint)) { return false; }
                using ConnectionMultiplexer redisConnectionGroup = ConnectionMultiplexer.Connect(cacheEndpoint);
                if (redisConnectionGroup == null) { return false; }
                IDatabase redisDb = redisConnectionGroup.GetDatabase();
                return true;
            } catch (Exception) {
                return false;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Initialize cache client
        /// </summary>
        /// <remarks></remarks>
        public CacheController(CoreController core) {
            try {
                this.core = core;
                //
                _globalInvalidationDate = null;
                remoteCacheInitialized = false;
                if (!allowCache) { return; }
                if (!core.serverConfig.enableRemoteCache) {
                    //
                    // -- read the clear marker before this core stores anything
                    _ = clearMarker?.getClearDate();
                    return;
                }
                //
                // -- Redis implementation
                string cacheEndpoint = core.serverConfig.awsElastiCacheConfigurationEndpoint;
                if (!string.IsNullOrEmpty(cacheEndpoint) && core.serverConfig.enableSharedRedisConnection) {
                    //
                    // -- shared multiplexer per process and endpoint. Handlers are registered once by the pool. Connect time is only paid by the first request.
                    long redisConnectStart = core.profiler == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
                    redisConnectionGroup = SharedRedisConnectionPool.shared.get(cacheEndpoint);
                    if (redisConnectStart != 0) { core.profiler?.recordRedisConnect(System.Diagnostics.Stopwatch.GetTimestamp() - redisConnectStart); }
                    if (redisConnectionGroup == null) {
                        //
                        // -- a recent connect failed, the endpoint is in back-off. Continue without remote cache, as after a failed connect
                        logger.Debug($"{core.logCommonMessage},Redis connect is in back-off after a failed attempt, will continue with remote cache disabled for this request.");
                        return;
                    }
                    // -- mark shared first: dispose must never close the pool's multiplexer, even on the early return below
                    redisConnectionIsShared = true;
                    if (!redisConnectionGroup.IsConnected) {
                        //
                        // -- the shared connection is reconnecting (Redis down). Skip remote cache for this request; the multiplexer reconnects in the background
                        logger.Debug($"{core.logCommonMessage},Redis shared connection is not connected, will continue with remote cache disabled for this request.");
                        return;
                    }
                    redisDb = redisConnectionGroup.GetDatabase();
                    remoteCacheInitialized = true;
                    if (SharedRedisConnectionPool.takeInvalidateAllPending(core.appConfig?.name)) {
                        //
                        // -- Redis was down and invalidations were skipped. Clear the whole cache once so no stale entry survives the outage
                        logger.Warn($"{core.logCommonMessage},Redis shared connection was restored, invalidating all cache once for the invalidations missed during the outage.");
                        //
                        // -- no page cache epoch bump here: this runs inside core.cache's constructor, and the bump reads site properties and writes
                        // -- through core.cache (recursion). The new global invalidation date already invalidates every page entry and the epoch key.
                        invalidateAll(false);
                    }
                } else if (!string.IsNullOrEmpty(cacheEndpoint)) {
                    //
                    // -- enableSharedRedisConnection=false: one connection per CacheController, disposed with it (behaviour before A1)
                    var options = SharedRedisConnectionPool.createOptions(cacheEndpoint);
                    long redisConnectStart = core.profiler == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
                    redisConnectionGroup = ConnectionMultiplexer.Connect(options);
                    if (redisConnectStart != 0) { core.profiler?.recordRedisConnect(System.Diagnostics.Stopwatch.GetTimestamp() - redisConnectStart); }
                    if (redisConnectionGroup != null) {
                        redisConnectionGroup.ConnectionFailed += (sender, e) => {
                            logger.Warn($"{core.logCommonMessage},Redis connection failed: {e.Exception?.Message}");
                        };
                        redisConnectionGroup.ConnectionRestored += (sender, e) => {
                            logger.Info($"{core.logCommonMessage},Redis connection restored");
                        };
                        redisDb = redisConnectionGroup.GetDatabase();
                        remoteCacheInitialized = true;
                    }
                }
            } catch (RedisConnectionException ex) {
                //
                // -- could not connect
                logger.Error(ex, $"{core.logCommonMessage},Exception initializing Redis connection, will continue with cache disabled.");
            } catch (Exception ex) {
                //
                // -- mystery except, but cannot let a connection error take down the application
                logger.Error(ex, $"{core.logCommonMessage},Exception initializing remote cache, will continue with cache disabled.");
            }
        }
        //
        //========================================================================
        /// <summary>
        /// get an object of type TData from cache. If the cache misses or is invalidated, null object is returned
        /// </summary>
        /// <typeparam name="TData"></typeparam>
        /// <param name="key">The text name for the cache entry</param>
        /// <returns></returns>
        public TData getObject<TData>(string key) {
            if (!allowCache) { return default; }
            if (string.IsNullOrEmpty(key)) { return default; }
            CacheKeyHashClass keyHash = createKeyHash(key);
            return getObject<TData>(keyHash);
        }
        //
        //========================================================================
        /// <summary>
        /// attempt cache getter, return true if hit, else miss, cachedocument valid if hit
        /// </summary>
        /// <typeparam name="TData"></typeparam>
        /// <param name="keyHash"></param>
        /// <param name="cacheDocument"></param>
        /// <returns></returns>
        public bool tryGetCacheDocument<TData>(CacheKeyHashClass keyHash, out CacheDocumentClass cacheDocument) {
            cacheDocument = null;
            try {
                if (!allowCache) { return default; }
                //
                // -- read cacheDocument (the object that holds the data object plus control fields)
                cacheDocument = getCacheDocument(keyHash);
                if (cacheDocument == null) { return false; }
                //
                // -- test for global invalidation
                int dateCompare = globalInvalidationDate.CompareTo(cacheDocument.saveDate);
                if (dateCompare >= 0) {
                    //
                    // -- global invalidation
                    logger.Trace($"{core.logCommonMessage},keyHash [{keyHash.key}], invalidated because cacheObject saveDate [{cacheDocument.saveDate}] is before the globalInvalidationDate [{globalInvalidationDate}]");
                    return false;
                }
                //
                // -- test all dependent objects for invalidation (if they have changed since this object changed, it is invalid)
                bool cacheHit = true;
                foreach (CacheKeyHashClass dependentKeyHash in cacheDocument.dependentKeyHashList) {
                    core.profiler?.recordDependencyCheck();
                    CacheDocumentClass dependantCacheDocument = getCacheDocument(dependentKeyHash);
                    if (dependantCacheDocument == null) {
                        // create dummy cache to validate future cache requests, fake saveDate as last globalinvalidationdate
                        storeCacheDocument(dependentKeyHash, new CacheDocumentClass(core.dateTimeNowMockable) {
                            keyPtrHash = null,
                            content = "",
                            saveDate = globalInvalidationDate
                        });
                    } else {
                        dateCompare = dependantCacheDocument.saveDate.CompareTo(cacheDocument.saveDate);
                        if (dateCompare >= 0) {
                            //
                            // -- invalidate because a dependent document was changed after the cacheDocument was saved
                            cacheHit = false;
                            logger.Trace($"{core.logCommonMessage},keyHash [{keyHash.key}], invalidated because the dependentKeyHash [{dependentKeyHash.key}] was modified [{dependantCacheDocument.saveDate}] after the cacheDocument's saveDate [{cacheDocument.saveDate}]");
                        }
                    }
                }
                return cacheHit;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                return true;
            }
        }
        //
        //========================================================================
        /// <summary>
        /// True if the whole cache or one of the dependencies was invalidated on or after saveDate. An object stored with that save date would not be used.
        /// </summary>
        internal bool isInvalidatedSince(DateTime saveDate, List<CacheKeyHashClass> dependentKeyHashList) {
            if (!allowCache) { return false; }
            if (globalInvalidationDate >= saveDate) { return true; }
            foreach (CacheKeyHashClass dependentKeyHash in dependentKeyHashList) {
                if (getCacheDocument(dependentKeyHash)?.saveDate >= saveDate) { return true; }
            }
            return false;
        }
        //
        //========================================================================
        /// <summary>
        /// Returns a check that is true when the whole cache was cleared, in any process, after saveDate. It needs no core and no database, and reads the
        /// marker file at most once a second. Always false with the remote cache, and if saveDate is not known.
        /// </summary>
        internal Func<bool> createClearedCheck(DateTime saveDate) {
            CacheClearMarker marker = clearMarker;
            if ((marker == null) || (saveDate == DateTime.MinValue)) { return () => false; }
            return () => marker.getClearDate() >= saveDate;
        }
        //
        //========================================================================
        /// <summary>
        /// get an object of type TData from cache. If the cache misses or is invalidated, null object is returned
        /// </summary>
        /// <typeparam name="TData"></typeparam>
        /// <param name="keyHash">The hashed key. Turn a Key (text name) to a has with createKeyHash().</param>
        /// <returns></returns>
        public TData getObject<TData>(CacheKeyHashClass keyHash) {
            try {
                if (!allowCache) { return default; }
                if (!tryGetCacheDocument<TData>(keyHash, out CacheDocumentClass cacheDocument)) { return default; }
                if ((cacheDocument.keyPtrHash != null) && !string.IsNullOrEmpty(cacheDocument.keyPtrHash.hash)) {
                    //
                    // -- this is a pointer key, load the primary
                    return getObject<TData>(cacheDocument.keyPtrHash);
                }
                if (cacheDocument.content is Newtonsoft.Json.Linq.JObject dataJObject) {
                    //
                    // -- newtonsoft types
                    return dataJObject.ToObject<TData>();
                }
                if (cacheDocument.content is Newtonsoft.Json.Linq.JArray dataJArray) {
                    //
                    // -- newtonsoft types
                    return dataJArray.ToObject<TData>();
                }
                if (cacheDocument.content == null) {
                    //
                    // -- if cache data was left as a string (might be empty), and return object is not string, there was an error
                    return default;
                }
                //
                // -- numbers from a json cache document are long or double, convert them to the type requested
                if (CacheValueController.tryConvert(cacheDocument.content, out TData value)) { return value; }
                //
                // -- object value did not match. return as miss
                logger.Warn($"{core.logCommonMessage},cache getObject failed to convert value to type, key [{keyHash.key}], type cached [{cacheDocument.content.GetType().FullName}], type requested [{typeof(TData).FullName}]");
                return default;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                return default;
            }
        }
        //
        //========================================================================
        /// <summary>
        /// get an object from cache. If the cache misses or is invalidated, return ""
        /// </summary>
        /// <param name="key">The text name for the cache entry.</param>
        /// <returns></returns>
        public string getText(string key) => getObject<string>(key) ?? "";
        //
        //========================================================================
        /// <summary>
        /// get an object from cache. If the cache misses or is invalidated, return 0
        /// </summary>
        /// <param name="key">The text name for the cache entry.</param>
        /// <returns></returns>
        public int getInteger(string key) => getObject<int>(key);
        //
        //========================================================================
        /// <summary>
        /// get an object from cache. If the cache misses or is invalidated, return 0.0
        /// </summary>
        /// <param name="key">The text name for the cache entry.</param>
        /// <returns></returns>
        public double getNumber(string key) => getObject<double>(key);
        //
        //========================================================================
        /// <summary>
        /// get an object from cache. If the cache misses or is invalidated, return minDate
        /// </summary>
        /// <param name="key">The text name for the cache entry.</param>
        /// <returns></returns>
        public DateTime getDate(string key) => getObject<DateTime>(key);
        //
        //========================================================================
        /// <summary>
        /// get an object from cache. If the cache misses or is invalidated, return false
        /// </summary>
        /// <param name="key">The text name for the cache entry.</param>
        /// <returns></returns>
        public bool getBoolean(string key) => getObject<bool>(key);
        //
        //====================================================================================================
        /// <summary>
        /// get a cache object from the cache. returns the cacheObject that wraps the object
        /// </summary>
        /// <param name="keyHash">The hashed key. Turn a Key (text name) to a has with createKeyHash().</param>
        /// <returns></returns>
        private CacheDocumentClass getCacheDocument(CacheKeyHashClass keyHash) {
            try {
                if (!allowCache) { return default; }
                CacheDocumentClass result = null;
                string typeMessage = "";
                RenderProfilerController profiler = core.profiler;
                //
                // -- request-scoped L1: a hit returns the document; a negative entry skips the remote read and continues to the local tiers
                RequestScopedCache l1Read = null;
                bool l1Miss = false;
                if (l1Active) {
                    l1Read = System.Threading.LazyInitializer.EnsureInitialized(ref l1);
                    long l1Start = profiler == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
                    bool l1Hit = l1Read.tryGet(keyHash.hash, out CacheDocumentClass l1Doc, out l1Miss);
                    if (l1Miss) { typeMessage = "request-l1-negative"; }
                    if (profiler != null) {
                        long l1Ticks = System.Diagnostics.Stopwatch.GetTimestamp() - l1Start;
                        if (l1Miss) {
                            profiler.recordL1Negative(l1Ticks);
                        } else {
                            profiler.recordCacheRead(RenderProfilerController.CacheTier.L1, l1Hit, l1Ticks);
                        }
                    }
                    if (l1Hit && !l1Miss) {
                        if (l1Doc.dependentKeyHashList == null) { l1Doc.dependentKeyHashList = new List<CacheKeyHashClass>(); }
                        logger.Trace($"{core.logCommonMessage},cache hit, cacheType [request-l1], key [{keyHash.key}], saveDate [{l1Doc.saveDate}]");
                        return l1Doc;
                    }
                }
                if (remoteCacheInitialized && !l1Miss) {
                    //
                    // -- use remote cache
                    typeMessage = "remote";
                    long remoteStart = profiler == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
                    try {
                        RedisKey redisKey = new RedisKey(keyHash.hash);
                        RedisValue redisValue = redisDb.StringGet(redisKey);
                        if (!redisValue.IsNull) {
                            string redisJson = redisValue;
                            result = Newtonsoft.Json.JsonConvert.DeserializeObject<CacheDocumentClass>(redisJson);
                            if (l1Read != null) {
                                if (result == null) {
                                    l1Read.remove(keyHash.hash);
                                } else {
                                    recordL1Set(l1Read.setFromRemoteRead(keyHash.hash, redisJson, result), profiler);
                                }
                            }
                        } else if (l1Read != null) {
                            recordL1Set(l1Read.setMiss(keyHash.hash), profiler);
                        }
                    } catch (Exception ex) {
                        //
                        // -- remote cache read failed, fall through to local memory/file cache
                        logger.Error(ex, $"{core.logCommonMessage},remote cache read failed, falling back to local");
                    }
                    if (profiler != null) { profiler.recordCacheRead(RenderProfilerController.CacheTier.Remote, result != null, System.Diagnostics.Stopwatch.GetTimestamp() - remoteStart); }
                }
                if ((result == null) && core.serverConfig.enableLocalMemoryCache) {
                    //
                    // -- local memory cache
                    typeMessage = "local-memory";
                    long memoryStart = profiler == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
                    result = (CacheDocumentClass)MemoryCache.Default[keyHash.hash];
                    if (profiler != null) { profiler.recordCacheRead(RenderProfilerController.CacheTier.LocalMemory, result != null, System.Diagnostics.Stopwatch.GetTimestamp() - memoryStart); }
                }
                if ((result == null) && core.serverConfig.enableLocalFileCache) {
                    //
                    // -- local file cache
                    typeMessage = "local-file";
                    long fileStart = profiler == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
                    string serializedDataObject = null;
                    using (System.Threading.Mutex mutex = new System.Threading.Mutex(false, keyHash.hash)) {
                        mutex.WaitOne();
                        serializedDataObject = core.privateFiles.readFileText("appCache\\" + FileController.sanitizePathFilename(keyHash.hash + ".txt", BaseModels.ServerConfigBaseModel.FilenameSanitizationLevelEnum.Permissive));
                        mutex.ReleaseMutex();
                    }
                    if (!string.IsNullOrEmpty(serializedDataObject)) {
                        result = DeserializeObject<CacheDocumentClass>(serializedDataObject);
                        storeCacheDocument_MemoryCache(keyHash, result);
                    }
                    if (profiler != null) { profiler.recordCacheRead(RenderProfilerController.CacheTier.LocalFile, result != null, System.Diagnostics.Stopwatch.GetTimestamp() - fileStart); }
                }
                //
                // -- log result
                if (result == null) {
                    logger.Trace($"{core.logCommonMessage},cache miss, cacheType [{typeMessage}], key [{keyHash.key}]");
                } else {
                    if (logger.IsTraceEnabled) {
                        if (result.content == null) {
                            logger.Trace($"{core.logCommonMessage},cache hit, cacheType [{typeMessage}], key [{keyHash.key}], saveDate [{result.saveDate}], content [null]");
                        } else {
                            string content = result.content.ToString();
                            content = ((content.Length > 50) ? (content.left(50) + "...") : content).Replace("\n", "").Replace("\r", "");
                            logger.Trace($"{core.logCommonMessage},cache hit, cacheType [{typeMessage}], key [{keyHash.key}], saveDate [{result.saveDate}], content [{content}]");
                        }
                    }
                }
                //
                // if dependentKeyList is null, return an empty list, not null
                if (result != null) {
                    //
                    // -- empty objects return nothing, empty lists return count=0
                    if (result.dependentKeyHashList == null) {
                        result.dependentKeyHashList = new List<CacheKeyHashClass>();
                    }
                }
                return result;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// save an object to cache, with invalidation date and dependency list
        /// </summary>
        /// <param name="key">The text name for the cache entry.</param>
        /// <param name="content">The object to be saved in the cache</param>
        /// <param name="invalidationDate">The dateTime when the cache should automatically invalidate</param>
        /// <param name="dependentKeyHashList">A list of hashed keys (text keys that have been hashed with createhashKey). If any of these keys are invalidated or updated, this object will be automatically invalidated.</param>
        /// <remarks></remarks>
        public void storeObject(string key, object content, DateTime invalidationDate, List<CacheKeyHashClass> dependentKeyHashList) {
            if (!allowCache) { return; }
            CacheKeyHashClass keyHash = createKeyHash(key);
            storeObject(keyHash, content, invalidationDate, dependentKeyHashList);
        }
        //
        //====================================================================================================
        /// <summary>
        /// save an object to cache, with invalidation date and dependentKeyList
        /// </summary>
        /// <param name="key">The text name for the cache entry.</param>
        /// <param name="content">The object to be saved in the cache</param>
        /// <param name="invalidationDate">The dateTime when the cache should automatically invalidate</param>
        /// <param name="dependentKeyList">A list of text keys.  
        /// If any of these keys are invalidated or updated, this object will be automatically invalidated. 
        /// In the AdminSite, each time a record is updated, the system invalidates an object named for the record's table, using createTableDependencyKey()
        /// To make this object invalidate when any record in a table is updated in the admin site, add a tableDependencyKey for that table
        /// </param>
        public void storeObject(string key, object content, DateTime invalidationDate, List<string> dependentKeyList) {
            if (!allowCache) { return; }
            CacheKeyHashClass keyHash = createKeyHash(key);
            List<CacheKeyHashClass> dependentKeyHashList = createKeyHashList(dependentKeyList);
            storeObject(keyHash, content, invalidationDate, dependentKeyHashList);
        }
        //
        //====================================================================================================
        /// <summary>
        /// save an object to cache, with invalidation date and dependentKeyList
        /// </summary>
        /// <param name="keyHash">The hashed name for the cache entry. Use createKeyHash() to create a keyhash from a text key.</param>
        /// <param name="content">The object to be saved in the cache</param>
        /// <param name="invalidationDate">The dateTime when the cache should automatically invalidate</param>
        /// <param name="dependentKeyHashList">A list of hashed keys.  
        /// If any of these keys are invalidated or updated, this object will be automatically invalidated. 
        /// In the AdminSite, each time a record is updated, the system invalidates an object named for the record's table, using createTableDependencyKey()
        /// To make this object invalidate when any record in a table is updated in the admin site, add a tableDependencyKey for that table
        /// </param>
        public void storeObject(CacheKeyHashClass keyHash, object content, DateTime invalidationDate, List<CacheKeyHashClass> dependentKeyHashList) {
            storeObject(keyHash, content, invalidationDate, dependentKeyHashList, core.dateTimeNowMonotonic);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Store an object with the save date the caller read (core.dateTimeNowMonotonic) before it read the data.
        /// A dependency invalidated while the data was being read is then newer than the object, so the object is not used.
        /// </summary>
        public void storeObject(string key, object content, List<CacheKeyHashClass> dependentKeyHashList, DateTime saveDate) {
            storeObject(createKeyHash(key), content, core.dateTimeNowMockable.AddDays(invalidationDaysDefault), dependentKeyHashList, saveDate);
        }
        //
        private void storeObject(CacheKeyHashClass keyHash, object content, DateTime invalidationDate, List<CacheKeyHashClass> dependentKeyHashList, DateTime saveDate) {
            try {
                if (!allowCache) { return; }
                var cacheDocument = new CacheDocumentClass(core.dateTimeNowMockable) {
                    content = content,
                    saveDate = saveDate,
                    invalidationDate = invalidationDate,
                    dependentKeyHashList = dependentKeyHashList
                };
                storeCacheDocument(keyHash, cacheDocument);
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// create a list of keyHash from a list of key
        /// </summary>
        /// <param name="keyList">A list of keys that need to be converted to a list of KeyHash</param>
        /// <returns></returns>
        public List<CacheKeyHashClass> createKeyHashList(List<string> keyList) {
            if (!allowCache) { return default; }
            var result = new List<CacheKeyHashClass>();
            foreach (var key in keyList) {
                result.Add(createKeyHash(key));
            }
            return result;
        }
        //
        //====================================================================================================
        /// <summary>
        /// save a cache value, compatible with legacy method signature.
        /// </summary>
        /// <param name="key">The text name for the cache entry.</param>
        /// <param name="content"></param>
        /// <param name="dependentKeyHashList">List of dependent keyHash (created with createKeyHash().</param>
        /// <remarks>If a dependent key is invalidated, it's parent key is also invalid. 
        /// ex - org/id/10 has primary contact person/id/99. if org/id/10 object includes person/id/99 object, then org/id/10 depends on person/id/99,
        /// and "person/id/99" is a dependent key for "org/id/10". When "org/id/10" is read, it checks all its dependent keys (person/id/99) and
        /// invalidates if any dependent key is invalid.</remarks>
        public void storeObject(string key, object content, List<CacheKeyHashClass> dependentKeyHashList) {
            storeObject(key, content, core.dateTimeNowMockable.AddDays(invalidationDaysDefault), dependentKeyHashList);
        }
        //
        //====================================================================================================
        /// <summary>
        /// save a cache value, compatible with legacy method signature.
        /// </summary>
        /// <param name="key">The text name for the cache entry.</param>
        /// <param name="content"></param>
        /// <param name="dependentKeyList">List of dependent keys.</param>
        /// <remarks>If a dependent key is invalidated, it's parent key is also invalid. 
        /// ex - org/id/10 has primary contact person/id/99. if org/id/10 object includes person/id/99 object, then org/id/10 depends on person/id/99,
        /// and "person/id/99" is a dependent key for "org/id/10". When "org/id/10" is read, it checks all its dependent keys (person/id/99) and
        /// invalidates if any dependent key is invalid.</remarks>
        public void storeObject(string key, object content, List<string> dependentKeyList) {
            storeObject(key, content, core.dateTimeNowMockable.AddDays(invalidationDaysDefault), dependentKeyList);
        }
        //
        //====================================================================================================
        /// <summary>
        /// save a cache value, compatible with legacy method signature.
        /// </summary>
        /// <param name="key">The text name for the cache entry.</param>
        /// <param name="content"></param>
        /// <param name="dependantKey">a dependent key.</param>
        /// <remarks>If a dependent key is invalidated, it's parent key is also invalid. 
        /// ex - org/id/10 has primary contact person/id/99. if org/id/10 object includes person/id/99 object, then org/id/10 depends on person/id/99,
        /// and "person/id/99" is a dependent key for "org/id/10". When "org/id/10" is read, it checks all its dependent keys (person/id/99) and
        /// invalidates if any dependent key is invalid.</remarks>
        public void storeObject(string key, object content, string dependantKey) {
            storeObject(key, content, core.dateTimeNowMockable.AddDays(invalidationDaysDefault), new List<CacheKeyHashClass> { createKeyHash(dependantKey) });
        }
        //
        //====================================================================================================
        /// <summary>
        /// save an object to cache, with invalidation date
        /// </summary>
        /// <param name="key">The text name for the cache entry.</param>
        /// <param name="content"></param>
        /// <param name="invalidationDate"></param>
        /// <remarks></remarks>
        public void storeObject(string key, object content, DateTime invalidationDate) {
            storeObject(key, content, invalidationDate, new List<CacheKeyHashClass> { });
        }
        //
        //====================================================================================================
        /// <summary>
        /// save an object to cache, for compatibility with existing site. Always use a key generated from createKey methods
        /// </summary>
        /// <param name="key">A text key</param>
        /// <param name="content"></param>
        public void storeObject(string key, object content) {
            storeObject(key, content, core.dateTimeNowMockable.AddDays(invalidationDaysDefault), new List<CacheKeyHashClass> { });
        }
        //
        //====================================================================================================
        /// <summary>
        /// save an object to cache, for compatibility with existing site. Always use a key generated from createKey methods
        /// </summary>
        /// <param name="key">The text name for the cache entry.</param>
        /// <param name="content"></param>
        public void storeObject(CacheKeyHashClass keyHash, object content) {
            storeObject(keyHash, content, core.dateTimeNowMockable.AddDays(invalidationDaysDefault), new List<CacheKeyHashClass> { });
        }
        ////
        //====================================================================================================
        /// <summary>
        /// set a key ptr. A ptr points to a normal key, creating an altername way to get/invalidate a cache.
        /// ex - image with id=10, guid={999}. The normal key="image/id/10", the alias Key="image/ccguid/{9999}"
        /// </summary>
        /// <param name="CP"></param>
        /// <param name="keyPtr"></param>
        /// <param name="data"></param>
        /// <remarks></remarks>
        public void storePtr(CacheKeyHashClass keyPtrHash, CacheKeyHashClass keyHash) {
            try {
                if (!allowCache) { return; }
                CacheDocumentClass cacheDocument = new CacheDocumentClass(core.dateTimeNowMockable) {
                    saveDate = core.dateTimeNowMonotonic,
                    invalidationDate = core.dateTimeNowMockable.AddDays(invalidationDaysDefault),
                    keyPtrHash = keyHash
                };
                storeCacheDocument(keyPtrHash, cacheDocument);
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// set a key ptr. A ptr points to a normal key, creating an altername way to get/invalidate a cache.
        /// ex - image with id=10, guid={999}. The normal key="image/id/10", the alias Key="image/ccguid/{9999}"
        /// </summary>
        /// <param name="keyPtr"></param>
        /// <param name="key">The text name for the cache entry.</param>
        public void storePtr(string keyPtr, string key) {
            if (!allowCache) { return; }
            CacheKeyHashClass keyPtrHash = createKeyHash(keyPtr);
            CacheKeyHashClass keyHash = createKeyHash(key);
            storePtr(keyPtrHash, keyHash);
        }
        //
        //====================================================================================================
        /// <summary>
        /// invalidates the entire cache (except those entires written with saveRaw)
        /// </summary>
        /// <remarks></remarks>
        public void invalidateAll() {
            invalidateAll(true);
        }
        //
        /// <summary>
        /// For core only. invalidateAll, but with local cache the other processes of the site are not told. For housekeeping, which must not restart the website.
        /// With the remote cache this is the same as invalidateAll.
        /// </summary>
        public void invalidateAllInThisProcess() {
            invalidateAll(true, false);
        }
        //
        /// <summary>
        /// With local cache, tell the other processes of the site to clear their cache. Does nothing with the remote cache, where every clear is shared.
        /// </summary>
        internal void tellOtherProcesses() {
            _ = clearMarker?.write();
        }
        //
        /// <summary>
        /// The task runner calls this when a task process has ended. If an install in that process did not reach its end, for example because it was killed,
        /// the cache is cleared for every process of the site. Never throws, the task runner still has to save the result of the task.
        /// </summary>
        /// <param name="processId"></param>
        /// <param name="startedUtc">a time just before the process was started</param>
        internal void finishInstallOfEndedProcess(int processId, DateTime startedUtc) {
            try {
                if (clearMarker?.takeUnfinishedInstall(processId, startedUtc) != true) { return; }
                logger.Warn($"{core.logCommonMessage},process [{processId}] ended before it told the other processes about a cache clear, for example during an install. The cache is cleared");
                invalidateAll();
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage},the cache could not be cleared after process [{processId}] ended");
            }
        }
        //
        /// <summary>
        /// invalidates the entire cache. With bumpPageCacheEpoch (every caller except the constructor's Redis-restore path) the page cache
        /// epoch is also bumped (S4 m3), so every invalidateAll caller (installs, build, metadata, tools, cp.Cache) makes cached pages miss
        /// at once on every server. The bump does nothing in page cache mode off and never throws.
        /// </summary>
        private void invalidateAll(bool bumpPageCacheEpoch, bool writeMarker = true) {
            try {
                if (!allowCache) { return; }
                if (l1 != null) {
                    l1.clear();
                    if (core.profiler != null) { core.profiler.l1Entries = 0; }
                }
                CacheKeyHashClass keyHash = createKeyHash(cacheNameGlobalInvalidationDate);
                storeCacheDocument(keyHash, new CacheDocumentClass(core.dateTimeNowMockable) { saveDate = core.dateTimeNowMonotonic });
                _globalInvalidationDate = null;
                //
                // -- local cache: tell the other processes of this site. An install holds this back and does it once at the end
                if (writeMarker) { tellOtherProcesses(); }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
            if (bumpPageCacheEpoch && !pageCacheEpochBumpInProgress) {
                //
                // -- guard: the mode read (site properties) must never re-enter invalidateAll and bump again
                pageCacheEpochBumpInProgress = true;
                try {
                    PageCacheController.bumpEpoch(core, this, "invalidateAll");
                } finally {
                    pageCacheEpochBumpInProgress = false;
                }
            }
        }
        private bool pageCacheEpochBumpInProgress;
        //
        //====================================================================================================
        /// <summary>
        /// The marker file that tells the other processes of this site that the cache was cleared. Null with the remote cache, where the clear date is shared.
        /// </summary>
        private CacheClearMarker clearMarker {
            get {
                if (!allowCache || core.serverConfig.enableRemoteCache) { return null; }
                if (_clearMarker != null) { return _clearMarker; }
                //
                // -- always the local folder, also when the site files are in remote storage
                string folder = core.appConfig?.localPrivatePath;
                if (string.IsNullOrEmpty(folder)) { return null; }
                string appName = core.appConfig.name;
                _clearMarker = CacheClearMarker.getShared(folder, CoreController.getUtcNowMonotonic, (ex, message) => logger.Error(ex, $"app [{appName}],{message}"));
                return _clearMarker;
            }
        }
        private CacheClearMarker _clearMarker;
        //
        //====================================================================================================
        /// <summary>
        /// For core only, addons do not need it: every install method already uses it.
        /// Use around an install, upgrade or uninstall: using var installScope = core.cache.beginInstall();
        /// An install calls invalidateAll many times, and an ASP.NET site restarts each time it sees a clear. Until the outermost scope ends, invalidateAll
        /// only clears the cache of this process. When it ends, also after an exception, this request drops its own lists and the other processes are told once,
        /// if anything was cleared or saved. Scopes can be nested, and installs in the same process can overlap: the last one that ends tells the others.
        /// With the remote cache the scope does nothing.
        /// </summary>
        public IDisposable beginInstall() {
            return new InstallScope(this);
        }
        private int installScopeDepth;
        //
        /// <summary>
        /// How long the end of an install waits for a marker file that is locked. Not in a web request, there it is tried again later.
        /// </summary>
        private static readonly TimeSpan installMarkerWait = TimeSpan.FromSeconds(12);
        //
        private sealed class InstallScope : IDisposable {
            private readonly CacheController cache;
            private readonly CacheClearMarker marker;
            private bool scopeEnded;
            //
            public InstallScope(CacheController cache) {
                this.cache = cache;
                cache.installScopeDepth++;
                marker = cache.clearMarker;
                marker?.hold();
            }
            //
            public void Dispose() {
                if (scopeEnded) { return; }
                scopeEnded = true;
                cache.installScopeDepth--;
                if (marker == null) { return; }
                bool tellOthers = marker.release();
                if (cache.installScopeDepth > 0) { return; }
                //
                // -- two steps, a problem in the first must not stop the signal. Never throw, that would hide the result or the exception of the install
                try {
                    //
                    // -- this request drops its own lists. Does not write the marker
                    cache.core.cacheRuntime.clear();
                } catch (Exception ex) {
                    logger.Error(ex, $"{cache.core.logCommonMessage},the lists of this request could not be cleared at the end of an install");
                }
                if (!tellOthers) { return; }
                try {
                    cache.invalidateAll();
                    if (!cache.core.isWebRequest) { marker.finishWrite(installMarkerWait); }
                } catch (Exception ex) {
                    logger.Error(ex, $"{cache.core.logCommonMessage},the cache could not be cleared at the end of an install");
                }
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// invalidate a key
        /// </summary>
        /// <param name="key">The text name for the cache entry.</param>
        public void invalidate(string key) {
            invalidate(createKeyHash(key), 5);
        }
        //
        //====================================================================================================
        /// <summary>
        /// invalidates a tag
        /// </summary>
        /// <param name="keyHash"></param>
        /// <param name="recursionLimit"></param>
        public void invalidate(CacheKeyHashClass keyHash, int recursionLimit = 5) {
            try {
                if (!allowCache) { return; }
                logger.Trace($"{core.logCommonMessage},invalidate, keyHash [key:{keyHash.key}], recursionLimit [{recursionLimit}]");
                if ((recursionLimit > 0) && (keyHash != null)) {
                    //
                    // if key is a ptr, we need to invalidate the real key
                    CacheDocumentClass cacheDocument = getCacheDocument(keyHash);
                    if (cacheDocument == null) {
                        //
                        // no cache for this key, if this is a dependency for another key, save invalidated
                        storeCacheDocument(keyHash, new CacheDocumentClass(core.dateTimeNowMockable) { saveDate = core.dateTimeNowMonotonic });
                    } else {
                        if (cacheDocument.keyPtrHash != null) {
                            //
                            // this key is an alias, invalidate it's parent key
                            invalidate(cacheDocument.keyPtrHash, --recursionLimit);
                        } else {
                            //
                            // key is a valid cache, invalidate it
                            storeCacheDocument(keyHash, new CacheDocumentClass(core.dateTimeNowMockable) { saveDate = core.dateTimeNowMonotonic });
                        }
                    }
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //========================================================================
        /// <summary>
        /// invalidate a cache for a single database record. If you know the table is in a content model, call the model's invalidateRecord. Use this when the content is a variable.
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="recordId"></param>
        public void invalidateRecordKey(int recordId, string tableName, string dataSourceName = "default") {
            invalidate(createRecordKeyHash(recordId, tableName, dataSourceName));
        }
        //
        //====================================================================================================
        /// <summary>
        /// invalidates a list of keys 
        /// </summary>
        /// <param name="keyList"></param>
        /// <remarks></remarks>
        public void invalidate(List<string> keyList) {
            try {
                if (!allowCache) { return; }
                foreach (var key in keyList) {
                    invalidate(key);
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// return the standard key for records. Store for this key should only be the object model for this id. Get for this key should return null or an object of the model.
        /// </summary>
        /// <param name="recordId"></param>
        /// <param name="tableName"></param>
        /// <param name="dataSourceName"></param>
        /// <returns></returns>
        public string createRecordKey(int recordId, string tableName, string dataSourceName) {
            string key = (String.IsNullOrWhiteSpace(dataSourceName)) ? "dbtable/default/" : "dbtable/" + dataSourceName.Trim().ToLowerInvariant() + "/";
            key += tableName.Trim().ToLowerInvariant() + "/id/" + recordId + "/";
            return key;
        }
        //
        //====================================================================================================
        public CacheKeyHashClass createRecordKeyHash(int recordId, string tableName, string dataSourceName) {
            return createKeyHash(createRecordKey(recordId, tableName, dataSourceName));
        }
        //
        //====================================================================================================
        /// <summary>
        /// return the standard key for records. Store for this key should only be the object model for this id. Get for this key should return null or an object of the model.
        /// </summary>
        /// <param name="recordId"></param>
        /// <param name="tableName"></param>
        /// <returns></returns>
        public string createRecordKey(int recordId, string tableName) {
            return createRecordKey(recordId, tableName, "default");
        }
        //
        //====================================================================================================
        /// <summary>
        /// return pointer key used in storePtr() to associate a guid to a record cache
        /// </summary>
        /// <param name="guid"></param>
        /// <param name="tableName"></param>
        /// <param name="dataSourceName"></param>
        /// <returns></returns>
        public string createRecordGuidPtrKey(string guid, string tableName, string dataSourceName) {
            return "dbptr/" + dataSourceName + "/" + tableName + "/ccguid/" + guid + "/";
        }
        //
        //====================================================================================================
        /// <summary>
        /// return pointer key used in storePtr() to associate a guid to a record cache
        /// </summary>
        /// <param name="recordGuid"></param>
        /// <param name="tableName"></param>
        /// <returns></returns>
        public string createRecordGuidPtrKey(string recordGuid, string tableName) {
            return createRecordGuidPtrKey(recordGuid, tableName, "default");
        }
        //
        //====================================================================================================
        /// <summary>
        /// return pointer key used in storePtr() to associate a name to a record cache
        /// </summary>
        /// <param name="recordName"></param>
        /// <param name="tableName"></param>
        /// <param name="datasourceName"></param>
        /// <returns></returns>
        public string createRecordNamePtrKey(string recordName, string tableName, string datasourceName) {
            return "dbptr/" + datasourceName + "/" + tableName + "/name/" + recordName + "/";
        }
        //
        //====================================================================================================
        /// <summary>
        /// return pointer key used in storePtr() to associate a name to a record cache
        /// </summary>
        /// <param name="recordName"></param>
        /// <param name="tableName"></param>
        /// <returns></returns>
        public string createRecordNamePtrKey(string recordName, string tableName) {
            return createRecordNamePtrKey(recordName, tableName, "default");
        }
        //
        //====================================================================================================
        /// <summary>
        /// create a key to store unmanaged content with store(). Managed content like database model should use createRecordKey and createTableDependencyKey.
        /// </summary>
        /// <param name="objectUniqueName">The unique key that describes the object. Ex. catalogitemList, or metadata-134</param>
        /// <returns></returns>
        private CacheKeyHashClass createKeyHash(string objectUniqueName) {
            var plainTextBytes = System.Text.Encoding.UTF8.GetBytes(createKey(objectUniqueName));
            return new CacheKeyHashClass {
                key = objectUniqueName,
                hash = Convert.ToBase64String(plainTextBytes)
            };
        }
        //
        //====================================================================================================
        /// <summary>
        /// convert a unique name to a cache key (not hashed)
        /// </summary>
        /// <param name="objectUniqueName"></param>
        /// <returns></returns>
        public string createKey(string objectUniqueName) {
            return core.appConfig.name + "-" + objectUniqueName;
        }
        //
        //====================================================================================================
        /// <summary>
        /// returns the system globalInvalidationDate. This is the date/time when the entire cache was last cleared. Every cache object saved before this date is considered invalid.
        /// With local cache, a clear in another process counts too (CacheClearMarker). That part is not kept for the life of the core, so a long-lived core also sees it.
        /// </summary>
        /// <value></value>
        /// <returns></returns>
        /// <remarks></remarks>
        private DateTime globalInvalidationDate {
            get {
                if (!allowCache) { return default; }
                bool setDefault = false;
                CacheKeyHashClass globalInvalidationDateKeyHash = createKeyHash(cacheNameGlobalInvalidationDate);
                if (_globalInvalidationDate == null) {
                    core.profiler?.recordGlobalInvalidationRead();
                    CacheDocumentClass dataObject = getCacheDocument(globalInvalidationDateKeyHash);
                    if (dataObject != null) {
                        _globalInvalidationDate = dataObject.saveDate;
                    }
                    if (_globalInvalidationDate == null) {
                        setDefault = true;
                    }
                }
                if (!_globalInvalidationDate.HasValue) {
                    setDefault = true;
                } else {
                    if ((GenericController.getDate(_globalInvalidationDate)).CompareTo(new DateTime(1990, 8, 7)) < 0) {
                        setDefault = true;
                    }
                }
                if (setDefault) {
                    _globalInvalidationDate = new DateTime(1990, 8, 7);
                    storeCacheDocument(globalInvalidationDateKeyHash, new CacheDocumentClass(core.dateTimeNowMockable) { saveDate = GenericController.getDate(_globalInvalidationDate) });
                }
                DateTime ownDate = GenericController.getDate(_globalInvalidationDate);
                DateTime markerDate = clearMarker?.getClearDate() ?? DateTime.MinValue;
                return (markerDate > ownDate) ? markerDate : ownDate;
            }
        }
        private DateTime? _globalInvalidationDate;
        //
        //====================================================================================================
        /// <summary>
        /// Page cache (S0 C15): read the global invalidation date and return false if that read throws. tryGetCacheDocument counts such
        /// an exception as a hit (fail open); the page cache calls this first and treats false as a miss (fail closed).
        /// After a successful read the date is kept for this request, so later reads in this request do not repeat it. With local cache it can still
        /// move forward when another process clears the cache.
        /// </summary>
        internal bool tryReadGlobalInvalidationDate() {
            try {
                _ = globalInvalidationDate;
                return true;
            } catch (Exception ex) {
                logger.Warn(ex, $"{core.logCommonMessage},global invalidation date could not be read");
                return false;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// The global invalidation date as a number, for process-wide caches that must follow invalidateAll in every process of the site.
        /// Returns false if it cannot be read; the caller must then not use its cached data.
        /// </summary>
        internal bool tryGetGlobalInvalidationStamp(out long stamp) {
            stamp = 0;
            if (!tryReadGlobalInvalidationDate()) { return false; }
            stamp = globalInvalidationDate.Ticks;
            return true;
        }
        //
        //====================================================================================================
        /// <summary>
        /// save object directly to cache.
        /// </summary>
        /// <param name="keyHash">The hashed key. Turn a Key (text name) to a has with createKeyHash().</param>
        /// <param name="cacheDocument">Either a string, a date, or a serializable object</param>
        /// <param name="invalidationDate"></param>
        /// <remarks></remarks>
        private void storeCacheDocument(CacheKeyHashClass keyHash, CacheDocumentClass cacheDocument) {
            try {
                if (!allowCache) { return; }
                //
                if (keyHash == null) {
                    throw new ArgumentException("cache key cannot be blank");
                }
                if (cacheDocument is null) {
                    logger.Trace($"{core.logCommonMessage},storeCacheDocument, cacheDocument null, key [{keyHash.key}]");
                    return;
                }
                string cacheTypeMsg = "";
                long writeStart = core.profiler == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
                if (core.serverConfig.enableRemoteCache) {
                    //
                    // -- save remote cache first (shared source of truth for multi-instance)
                    cacheTypeMsg = "remote";
                    if (remoteCacheInitialized) {
                        //
                        // -- keep the request-scoped L1 coherent with this write, even if the Redis write below fails, so this request sees its own write
                        RequestScopedCache l1Write = l1Active ? System.Threading.LazyInitializer.EnsureInitialized(ref l1) : l1;
                        string jsonCacheDocument = null;
                        try {
                            var redisKey = new RedisKey(keyHash.hash);
                            jsonCacheDocument = SerializeObject(cacheDocument);
                            if (l1Write != null) { recordL1Set(l1Write.setFromWrite(keyHash.hash, jsonCacheDocument), core.profiler); }
                            var redisValue = new RedisValue(jsonCacheDocument);
                            TimeSpan redisTimeSpan = cacheDocument.invalidationDate.Subtract(core.dateTimeNowMockable);
                            if (redisTimeSpan <= TimeSpan.Zero) {
                                redisDb.StringSet(redisKey, redisValue, flags: CommandFlags.FireAndForget);
                            } else {
                                redisDb.StringSet(redisKey, redisValue, redisTimeSpan, flags: CommandFlags.FireAndForget);
                            }
                        } catch (Exception ex) {
                            //
                            // -- if the document could not be serialized, L1 was not updated; drop the old entry so it cannot be returned
                            if ((l1Write != null) && (jsonCacheDocument == null)) { l1Write.remove(keyHash.hash); }
                            //
                            // -- remote cache write failed, continue with local caches
                            logger.Error(ex, $"{core.logCommonMessage},remote cache write failed, continuing with local caches");
                        }
                    }
                }
                if (core.serverConfig.enableLocalMemoryCache) {
                    //
                    // -- save local memory cache
                    cacheTypeMsg = "local-memory";
                    storeCacheDocument_MemoryCache(keyHash, cacheDocument);
                }
                if (core.serverConfig.enableLocalFileCache) {
                    //
                    // -- save local file cache
                    cacheTypeMsg = "local-file";
                    string serializedData = SerializeObject(cacheDocument);
                    using System.Threading.Mutex mutex = new System.Threading.Mutex(false, keyHash.hash); mutex.WaitOne();
                    core.privateFiles.saveFile("appCache\\" + FileController.sanitizePathFilename(keyHash + ".txt", BaseModels.ServerConfigBaseModel.FilenameSanitizationLevelEnum.Permissive), serializedData);
                    mutex.ReleaseMutex();
                }
                if (writeStart != 0) { core.profiler?.recordCacheWrite(System.Diagnostics.Stopwatch.GetTimestamp() - writeStart); }
                string depKey = cacheDocument.keyPtrHash?.key ?? "";
                string dependentKeyHashList = cacheDocument.dependentKeyHashList is null ? "" : cacheDocument.dependentKeyHashList.Count == 0 ? "" : string.Join(",", cacheDocument.dependentKeyHashList);
                logger.Trace($"{core.logCommonMessage},cacheType [{cacheTypeMsg}], key [{keyHash.key}], invalidationDate [{cacheDocument.invalidationDate}], depends on [{dependentKeyHashList}], points to key [{depKey}]");
                //
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// update profiler counters after an L1 add, and log the first cap clear for this core
        /// </summary>
        private void recordL1Set(RequestScopedCache.SetResult setResult, RenderProfilerController profiler) {
            switch (setResult) {
                case RequestScopedCache.SetResult.StoredAfterClear:
                    profiler?.recordL1Clear();
                    if (!l1CapClearLogged) {
                        l1CapClearLogged = true;
                        logger.Debug($"{core.logCommonMessage},request-scoped cache reached its limit ({RequestScopedCache.maxEntries} entries or {RequestScopedCache.maxTotalChars} chars) and was cleared");
                    }
                    break;
                case RequestScopedCache.SetResult.Skipped:
                    profiler?.recordL1Skip();
                    break;
            }
            if (profiler != null) { profiler.l1Entries = l1?.count ?? 0; }
        }
        //
        //====================================================================================================
        /// <summary>
        /// save cacheDocument to memory cache
        /// </summary>
        /// <param name="keyHash">key converted to serverKey with app name and code version</param>
        /// <param name="cacheDocument"></param>
        private void storeCacheDocument_MemoryCache(CacheKeyHashClass keyHash, CacheDocumentClass cacheDocument) {
            if (!allowCache) { return; }
            ObjectCache cache = MemoryCache.Default;
            CacheItemPolicy policy = new CacheItemPolicy {
                AbsoluteExpiration = cacheDocument.invalidationDate
            };
            cache.Set(keyHash.hash, cacheDocument, policy);
        }
        //
        //====================================================================================================
        /// <summary>
        /// invalidate the Table Dependency Key. This will invalidate any key set to be dependent on this key
        /// </summary>
        /// <param name="core"></param>
        public void invalidateTableDependencyKey(string tableName) {
            if (!allowCache) { return; }
            storeObject(createTableDependencyKeyHash(tableName), core.dateTimeNowMockable);
            clearMarker?.noteChange();
        }
        //
        //====================================================================================================
        /// <summary>
        /// create a table dependency key, used in store() to invalidate the content if any record in the table is modified
        /// </summary>
        /// <param name="tableName"></param>
        /// <param name="dataSourceName"></param>
        /// <returns></returns>
        public CacheKeyHashClass createTableDependencyKeyHash(string tableName, string dataSourceName) {
            return createKeyHash(createTableDependencyKey(tableName, dataSourceName));
        }
        //
        public string createTableDependencyKey(string tableName, string dataSourceName) {
            return "tabledependency/" + ((String.IsNullOrWhiteSpace(dataSourceName)) ? "default/" + tableName.Trim().ToLowerInvariant() + "/" : dataSourceName.Trim().ToLowerInvariant() + "/" + tableName.Trim().ToLowerInvariant() + "/");
        }
        //
        //====================================================================================================
        /// <summary>
        /// create a table dependency key, used in store() to invalidate the content if any record in the table is modified
        /// </summary>
        /// <param name="tableName"></param>
        /// <returns></returns>
        public CacheKeyHashClass createTableDependencyKeyHash(string tableName) {
            return createTableDependencyKeyHash(tableName, "default");
        }
        public string createTableDependencyKey(string tableName) {
            return createTableDependencyKey(tableName, "default");
        }
        //
        //====================================================================================================
        //
        #region  IDisposable Support 
        //
        // this class must implement System.IDisposable
        // never throw an exception in dispose
        // Do not change or add Overridable to these methods.
        // Put cleanup code in Dispose(ByVal disposing As Boolean).
        //====================================================================================================
        //
        protected bool disposed;
        //
        public void Dispose() {
            // do not add code here. Use the Dispose(disposing) overload
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        //
        ~CacheController() {
            // do not add code here. Use the Dispose(disposing) overload
            Dispose(false);
        }
        //
        //====================================================================================================
        /// <summary>
        /// dispose.
        /// </summary>
        /// <param name="disposing"></param>
        protected virtual void Dispose(bool disposing) {
            if (!this.disposed) {
                this.disposed = true;
                if (disposing) {
                    l1?.clear();
                    l1 = null;
                    //
                    // -- never close the shared multiplexer, other requests use it
                    if ((redisConnectionGroup != null) && !redisConnectionIsShared) {
                        redisConnectionGroup.Close();
                        redisConnectionGroup.Dispose();
                    }
                }
                //
                // cleanup non-managed objects
            }
        }
        #endregion
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }
}