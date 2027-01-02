using Amazon.Runtime.Internal.Util;
using Amazon.SimpleEmail;
using Contensive.Models.Db;
using Contensive.Processor.Addons.AdminSite;
using Contensive.Processor.Models.Domain;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;

namespace Contensive.Processor.Controllers {
    //
    /// <summary>
    /// object to organize all the in-memory non-persistent cache in one place
    /// </summary>
    public class CacheRuntimeController {
        // 
        public CacheRuntimeController(CoreController core) {
            this.core = core;
        }
        private readonly CoreController core;
        //
        //====================================================================================================
        /// <summary>
        /// clear the runtime cache for this table
        /// </summary>
        /// <param name="tableName"></param>
        public void clearTable(string tableName) {
            //
            logger.Trace($"{core.logCommonMessage},CacheRuntime.clearTable [{tableName}]");
            //
            switch (tableName.ToLowerInvariant()) {
                case "ccaggregatefunctions": {
                        clearAddon();
                        break;
                    }
                case "cclinkaliases": {
                        clearLinkAlias();
                        break;
                    }
                case "cclayouts": {
                        clearLayout();
                        break;
                    }
                case "ccaddoncollections": {
                        clearAddonCollectionIdentity();
                        break;
                    }
                case "ccaddonpagerules":
                case "ccaddontemplaterules": {
                        clearAddonRules();
                        break;
                    }
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Clear all data from the metaData current instance. Next request will load from cache.
        /// </summary>
        public void clear() {
            //
            logger.Trace($"{core.logCommonMessage},CacheRuntime.clear");
            //
            clearLinkAlias();
            clearLayout();
            clearAddon();
            clearAddonRules();
            //
            if (_dataSourceDictionary != null) { _dataSourceDictionary = null; }
            metaDataDictionary.Clear();
            tableSchemaDictionary.Clear();
            TableColumnNameCache.shared.clearApp(core.appConfig?.name);
            clearAddonCollectionIdentity();
            contentNameIdDictionary_Clear();
            assemblyFileDict.Clear();
            domainDictionary = new();
            content_Clear();
            assemblyFileDict_Clear();
        }
        //
        //===================================================================================================
        /// <summary>
        /// List of datasources. The default datasourse is the first entry, and is populated from the initialization configuration. Additional datasources come from the datasources content in the primary datasourse.
        /// </summary>
        public Dictionary<string, DataSourceModel> dataSourceDictionary {
            get {
                if (_dataSourceDictionary == null) {
                    _dataSourceDictionary = DataSourceModel.getNameDict(core.cpParent);
                }
                return _dataSourceDictionary;
            }
        }
        private Dictionary<string, DataSourceModel> _dataSourceDictionary;
        //
        //===================================================================================================
        /// <summary>
        /// provide an addon cache object lazy populated from the Domain.addonCacheModel. This object provides an
        /// interface to lookup read addon data and common lists
        /// </summary>
        public CacheStore_AddonModel addonCache {
            get {
                if (_addonCache != null) { return _addonCache; }
                //
                logger.Trace($"{core.logCommonMessage},CacheRuntime.addonCache constuctor");
                //
                // -- populate local version from cache
                _addonCacheDate = core.dateTimeNowMonotonic;
                _addonCache = core.cache.getObject<CacheStore_AddonModel>(cacheName_addonCache);
                if(_addonCache != null && !_addonCache.isEmpty) { return _addonCache; }
                //
                // -- rebuild cache
                core.profiler?.markRebuild("addonCache");
                List<CacheKeyHashClass> dependencyList = [
                    core.cache.createTableDependencyKeyHash(AddonModel.tableMetadata.tableNameLower),
                    core.cache.createTableDependencyKeyHash(AddonIncludeRuleModel.tableMetadata.tableNameLower)
                ];
                for (int attempt = 1; attempt <= 2; attempt++) {
                    //
                    // -- save date is read before the data, so a clear or an addon saved during the read invalidates this entry
                    _addonCacheDate = core.dateTimeNowMonotonic;
                    _addonCache = new CacheStore_AddonModel(core);
                    //
                    // -- building the list saves an addon that has no guid or name. Then read it again, or it is stored already invalid
                    if (!core.cache.isInvalidatedSince(_addonCacheDate, dependencyList)) { break; }
                }
                //
                // -- save cache
                core.cache.storeObject(cacheName_addonCache, _addonCache, dependencyList, _addonCacheDate);
                return _addonCache;
            }
        }
        private CacheStore_AddonModel _addonCache;
        //
        /// <summary>
        /// When this request read addonCache. Anything built from that list and cached must be saved with a date that is not later, or an old list gets a new date.
        /// </summary>
        internal DateTime addonCacheDate {
            get {
                _ = addonCache;
                return _addonCacheDate;
            }
        }
        private DateTime _addonCacheDate;
        //
        /// <summary>
        /// Load the lists the route map is built from, and return the save date for the route map. Loading one of them can save a record (an addon without guid,
        /// a page without link alias), and then the date of the other one is too old. Both are then read again, or the route map is stored already invalid and
        /// an ASP.NET site restarts once more.
        /// </summary>
        internal DateTime loadRouteLists() {
            List<CacheKeyHashClass> dependencyList = [
                core.cache.createTableDependencyKeyHash(AddonModel.tableMetadata.tableNameLower),
                core.cache.createTableDependencyKeyHash(LinkAliasModel.tableMetadata.tableNameLower)
            ];
            for (int attempt = 1; ; attempt++) {
                DateTime addonDate = addonCacheDate;
                _ = linkAliasNameDict;
                DateTime saveDate = (addonDate < linkAliasStoreDate) ? addonDate : linkAliasStoreDate;
                if ((attempt == 2) || !core.cache.isInvalidatedSince(saveDate, dependencyList)) { return saveDate; }
                clearAddon();
                clearLinkAlias();
            }
        }
        internal const string cacheName_addonCache = "addonCache";
        //
        //===================================================================================================
        /// <summary>
        /// The page and template addon dependencies (add-on page rules, add-on template rules), lazy populated from cache.
        /// An empty store (a site with no rules) is a valid cached value, so it is not rebuilt on every request.
        /// Resolution to addons goes through addonCache, so addon changes are covered by its dependencies.
        /// </summary>
        public CacheStore_AddonRulesModel addonRulesCache {
            get {
                if (_addonRulesCache != null) { return _addonRulesCache; }
                //
                logger.Trace($"{core.logCommonMessage},CacheRuntime.addonRulesCache constuctor");
                //
                // -- populate local version from cache. No isEmpty test: a site with zero rules must not rebuild on every request
                _addonRulesCache = core.cache.getObject<CacheStore_AddonRulesModel>(cacheName_addonRulesCache);
                if (_addonRulesCache != null) { return _addonRulesCache; }
                //
                // -- rebuild cache
                core.profiler?.markRebuild("addonRules");
                //
                // -- save date is read before the data, so a clear or a rule saved during the read invalidates this entry
                DateTime saveDate = core.dateTimeNowMonotonic;
                _addonRulesCache = new CacheStore_AddonRulesModel(core);
                List<CacheKeyHashClass> dependencyList = [
                    core.cache.createTableDependencyKeyHash(AddonTemplateRuleModel.tableMetadata.tableNameLower),
                    core.cache.createTableDependencyKeyHash(AddonPageRuleModel.tableMetadata.tableNameLower)
                ];
                core.cache.storeObject(cacheName_addonRulesCache, _addonRulesCache, dependencyList, saveDate);
                return _addonRulesCache;
            }
        }
        private CacheStore_AddonRulesModel _addonRulesCache;
        internal const string cacheName_addonRulesCache = "addonRulesCache";
        //
        /// <summary>
        /// method to clear the core instance of the addon rules store and invalidate its cache entry
        /// </summary>
        public void clearAddonRules() {
            //
            logger.Trace($"{core.logCommonMessage},CacheRuntime.clearAddonRules");
            //
            core.cache.invalidate(cacheName_addonRulesCache);
            _addonRulesCache = null;
        }
        //
        //===================================================================================================
        /// <summary>
        /// The fields of an addon collection needed to find its assemblies
        /// </summary>
        public class AddonCollectionIdentity {
            public string name { get; set; }
            public string ccguid { get; set; }
        }
        //
        //===================================================================================================
        /// <summary>
        /// The collection of a dotnet addon, for executing the addon. Runs once per dotnet addon on a page, so it reads a cached list instead of the database.
        /// The result has only id, name and ccguid. Do not save it, and use DbBaseModel.create when other fields are needed.
        /// A collection that is not in the list (added by another process) is read from the database. Returns null if it does not exist.
        /// </summary>
        /// <param name="collectionId"></param>
        /// <returns></returns>
        public AddonCollectionModel getAddonCollectionForExecution(int collectionId) {
            if (collectionId <= 0) { return null; }
            if (addonCollectionIdentityDict.TryGetValue(collectionId, out AddonCollectionIdentity identity)) {
                return new AddonCollectionModel { id = collectionId, name = identity.name, ccguid = identity.ccguid };
            }
            return DbBaseModel.create<AddonCollectionModel>(core.cpParent, collectionId);
        }
        //
        private Dictionary<int, AddonCollectionIdentity> addonCollectionIdentityDict {
            get {
                if (_addonCollectionIdentityDict != null) { return _addonCollectionIdentityDict; }
                _addonCollectionIdentityDict = core.cache.getObject<Dictionary<int, AddonCollectionIdentity>>(cacheName_addonCollectionIdentity);
                if (_addonCollectionIdentityDict != null) { return _addonCollectionIdentityDict; }
                //
                // -- rebuild cache
                core.profiler?.markRebuild("addonCollectionIdentity");
                //
                // -- save date is read before the data, so a collection saved during the read invalidates this entry
                DateTime saveDate = core.dateTimeNowMonotonic;
                var result = new Dictionary<int, AddonCollectionIdentity>();
                using (DataTable dt = core.db.executeQuery($"select id,name,ccguid from {AddonCollectionModel.tableMetadata.tableNameLower} where (active>0)")) {
                    foreach (DataRow row in dt.Rows) {
                        result[GenericController.getInteger(row["id"])] = new AddonCollectionIdentity {
                            name = GenericController.getText(row["name"]),
                            ccguid = GenericController.getText(row["ccguid"])
                        };
                    }
                }
                List<CacheKeyHashClass> dependencyList = [core.cache.createTableDependencyKeyHash(AddonCollectionModel.tableMetadata.tableNameLower)];
                core.cache.storeObject(cacheName_addonCollectionIdentity, result, dependencyList, saveDate);
                _addonCollectionIdentityDict = result;
                return result;
            }
        }
        private Dictionary<int, AddonCollectionIdentity> _addonCollectionIdentityDict;
        internal const string cacheName_addonCollectionIdentity = "addonCollectionIdentity";
        //
        /// <summary>
        /// clear the core instance of the collection list and invalidate its cache entry
        /// </summary>
        public void clearAddonCollectionIdentity() {
            core.cache.invalidate(cacheName_addonCollectionIdentity);
            _addonCollectionIdentityDict = null;
        }
        //
        /// <summary>
        /// Call after a collection record is saved or deleted outside DbBaseModel, so no process keeps the old collection list
        /// </summary>
        internal void invalidateAddonCollections() {
            core.cache.invalidateTableDependencyKey(AddonCollectionModel.tableMetadata.tableNameLower);
            clearAddonCollectionIdentity();
        }
        //
        /// <summary>
        /// method to clear the core instance of routeMap. Explained in routeMap.
        /// </summary>
        public void clearAddon() {
            //
            logger.Trace($"{core.logCommonMessage},CacheRuntime.clearAddon");
            //
            core.cache.invalidate(cacheName_addonCache);
            _addonCache = null;
        }
        //
        //===================================================================================================
        /// <summary>
        /// Dictionary of cdef, index by name
        /// </summary>
        internal Dictionary<string, Models.Domain.ContentMetadataModel> metaDataDictionary { get; set; }
        //
        //===================================================================================================
        /// <summary>
        /// Dictionary of tableschema, index by name
        /// </summary>
        internal Dictionary<string, Models.Domain.TableSchemaModel> tableSchemaDictionary { get; set; }
        //
        //===================================================================================================
        /// <summary>
        /// lookup contentId by contentName
        /// </summary>
        internal Dictionary<string, int> contentNameIdDictionary {
            get {
                if (_contentNameIdDictionary == null) {
                    _contentNameIdDictionary = new Dictionary<string, int>();
                }
                return _contentNameIdDictionary;
            }
        }
        internal Dictionary<string, int> _contentNameIdDictionary;
        //
        private void contentNameIdDictionary_Clear() {
            _contentNameIdDictionary = null;
        }
        //
        //===================================================================================================
        /// <summary>
        /// A dictionary of addon collection.namespace.class and the file assembly where it was found. Built during execution, stored in cache
        /// </summary>
        public ConcurrentDictionary<string, AssemblyFileDetails> assemblyFileDict {
            get {
                if (_assemblyFileDict != null) { return _assemblyFileDict; }
                //
                // -- entries are added to this list during the request and it is saved again, so it keeps the date it was read
                _assemblyFileDictDate = core.dateTimeNowMonotonic;
                //
                // -- if remote-mode collections.xml file is updated, invalidate cache
                if (!core.privateFiles.localFileStale(AddonController.getPrivateFilesAddonPath() + "Collections.xml")) {
                    _assemblyFileDict = core.cache.getObject<ConcurrentDictionary<string, AssemblyFileDetails>>(AssemblyFileDictCacheName);
                }
                if (_assemblyFileDict == null) {
                    _assemblyFileDict = new ConcurrentDictionary<string, AssemblyFileDetails>();
                }
                return _assemblyFileDict;
            }
        }
        //
        private ConcurrentDictionary<string, AssemblyFileDetails> _assemblyFileDict;
        private DateTime _assemblyFileDictDate;
        private const string AssemblyFileDictCacheName = "assemblyFileDict";
        //
        private void assemblyFileDict_Clear() {
            _assemblyFileDict = null;
            core.cache.invalidate(AssemblyFileDictCacheName);
        }
        //
        /// <summary>
        /// update cache for assemblyList_AddonsFound
        /// </summary>
        public void assemblyFileDict_save() {
            //
            logger.Trace($"{core.logCommonMessage},CacheRuntime.assemblyFileDict_save");
            //
            var dependentKeyList = new List<CacheKeyHashClass> {
                core.cache.createTableDependencyKeyHash(AddonModel.tableMetadata.tableNameLower),
                core.cache.createTableDependencyKeyHash(AddonCollectionModel.tableMetadata.tableNameLower)
            };
            core.cache.storeObject(AssemblyFileDictCacheName, _assemblyFileDict, dependentKeyList, _assemblyFileDictDate);
        }
        //
        //===================================================================================================
        /// <summary>
        /// domains configured for this app. keys are lowercase
        /// </summary>
        public Dictionary<string, DomainModel> domainDictionary { get; set; }
        //
        //
        //===================================================================================================
        /// <summary>
        /// layoutsfor this app. keys are lowercase
        /// </summary>
        public class LayoutDict {
            public Dictionary<int, LayoutModel> layoutIdDict { get; set; } = new();
            public Dictionary<string, LayoutModel> layoutGuidDict { get; set; } = new(StringComparer.InvariantCultureIgnoreCase);
            public Dictionary<string, LayoutModel> layoutNameDict { get; set; } = new(StringComparer.InvariantCultureIgnoreCase);
        }
        //
        /// <summary>
        /// clear layouts
        /// </summary>
        public void clearLayout() {
            layoutIdDict_Local = null;
            layoutGuidDict_Local = null;
            layoutNameDict_Local = null;
        }
        //
        /// <summary>
        /// load and return the layout dictionaries
        /// </summary>
        /// <returns></returns>
        private LayoutDict getLayoutDict() {
            //
            logger.Trace($"{core.logCommonMessage},CacheRuntime.getLayoutDict");
            //
            string cacheKey = "layoutDict";
            LayoutDict layoutDict = core.cache.getObject<LayoutDict>(cacheKey);
            if (layoutDict != null) { return layoutDict; }
            //
            // -- load from db
            core.profiler?.markRebuild("layoutDict");
            DateTime saveDate = core.dateTimeNowMonotonic;
            layoutDict = new LayoutDict();
            foreach (LayoutModel record in DbBaseModel.createList<LayoutModel>(core.cpParent)) {
                if (!layoutDict.layoutIdDict.ContainsKey(record.id)) {
                    layoutDict.layoutIdDict.Add(record.id, record);
                }
                if (!string.IsNullOrEmpty(record.ccguid) && !layoutDict.layoutGuidDict.ContainsKey(record.ccguid)) {
                    layoutDict.layoutGuidDict.Add(record.ccguid, record);
                }
                if (!string.IsNullOrEmpty(record.name) && !layoutDict.layoutNameDict.ContainsKey(record.name)) {
                    layoutDict.layoutNameDict.Add(record.name, record);
                }
            }
            //
            // -- update cache
            var dependentKeyHastList = new List<CacheKeyHashClass>() { core.cache.createTableDependencyKeyHash(LayoutModel.tableMetadata.tableNameLower) };
            core.cache.storeObject(cacheKey, layoutDict, dependentKeyHastList, saveDate);
            return layoutDict;
        }
        //
        /// <summary>
        /// cache dictionary of layout by id
        /// </summary>
        public Dictionary<int, LayoutModel> layoutIdDict {
            get {
                if (layoutIdDict_Local != null) { return layoutIdDict_Local; }
                LayoutDict layout = getLayoutDict();
                layoutIdDict_Local = layout.layoutIdDict;
                layoutGuidDict_Local = layout.layoutGuidDict;
                layoutNameDict_Local = layout.layoutNameDict;
                return layoutIdDict_Local;
            }
        }
        private Dictionary<int, LayoutModel> layoutIdDict_Local;
        //
        /// <summary>
        /// cache dictionary of layout by name
        /// </summary>
        public Dictionary<string, LayoutModel> layoutNameDict {
            get {
                if (layoutNameDict_Local != null) { return layoutNameDict_Local; }
                LayoutDict layout = getLayoutDict();
                layoutIdDict_Local = layout.layoutIdDict;
                layoutGuidDict_Local = layout.layoutGuidDict;
                layoutNameDict_Local = layout.layoutNameDict;
                return layoutNameDict_Local;
            }
        }
        private Dictionary<string, LayoutModel> layoutNameDict_Local;
        //
        /// <summary>
        /// cache dictionary of layout by id
        /// </summary>
        public Dictionary<string, LayoutModel> layoutGuidDict {
            get {
                if (layoutGuidDict_Local != null) { return layoutGuidDict_Local; }
                LayoutDict layout = getLayoutDict();
                layoutIdDict_Local = layout.layoutIdDict;
                layoutGuidDict_Local = layout.layoutGuidDict;
                layoutNameDict_Local = layout.layoutNameDict;
                return layoutGuidDict_Local;
            }
        }
        private Dictionary<string, LayoutModel> layoutGuidDict_Local;
        //
        //===================================================================================================
        //
        public class LinkAliasStoreModel {
            public Dictionary<int, LinkAliasModel> linkAliasIdDict { get; set; } = new();
            public Dictionary<string, LinkAliasModel> linkAliasGuidDict { get; set; } = new(StringComparer.InvariantCultureIgnoreCase);
            public Dictionary<string, LinkAliasModel> linkAliasNameDict { get; set; } = new(StringComparer.InvariantCultureIgnoreCase);
            public Dictionary<string, LinkAliasModel> linkAliasKeyDict { get; set; } = new(StringComparer.InvariantCultureIgnoreCase);
        }
        //
        /// <summary>
        /// clear store
        /// </summary>
        public void clearLinkAlias() {
            //
            logger.Trace($"{core.logCommonMessage},CacheRuntime.clearLinkAlias");
            //
            linkAliasIdDict_Local = null;
            linkAliasGuidDict_Local = null;
            linkAliasNameDict_Local = null;
            linkAliasKeyDict_Local = null;
        }
        //
        /// <summary>
        /// When this request read the link alias lists. Same use as addonCacheDate.
        /// </summary>
        internal DateTime linkAliasStoreDate { get; private set; }
        //
        /// <summary>
        /// load and return the LinkAlias dictionaries
        /// </summary>
        /// <returns></returns>
        private LinkAliasStoreModel getLinkAliasStore() {
            //
            logger.Trace($"{core.logCommonMessage},CacheRuntime.getLinkAliasStore");
            //
            string cacheKey = "LinkAliasStore";
            linkAliasStoreDate = core.dateTimeNowMonotonic;
            LinkAliasStoreModel linkAliasStore = core.cache.getObject<LinkAliasStoreModel>(cacheKey);
            if (linkAliasStore != null) { return linkAliasStore; }
            //
            // -- verify all page records have linkalias
            PageContentModel.verifyPageUrl(core.cpParent);
            //
            // -- load from db
            core.profiler?.markRebuild("linkAliasStore");
            //
            // -- after verifyPageUrl, which can save link aliases
            linkAliasStoreDate = core.dateTimeNowMonotonic;
            linkAliasStore = new LinkAliasStoreModel();
            foreach (LinkAliasModel linkAlias in DbBaseModel.createList<LinkAliasModel>(core.cpParent,"","id desc")) {
                if (!linkAliasStore.linkAliasIdDict.ContainsKey(linkAlias.id)) {
                    linkAliasStore.linkAliasIdDict.Add(linkAlias.id, linkAlias);
                }
                if (!string.IsNullOrEmpty(linkAlias.ccguid) && !linkAliasStore.linkAliasGuidDict.ContainsKey(linkAlias.ccguid)) {
                    linkAliasStore.linkAliasGuidDict.Add(linkAlias.ccguid, linkAlias);
                }
                if (!string.IsNullOrEmpty(linkAlias.name) && !linkAliasStore.linkAliasNameDict.ContainsKey(linkAlias.name)) {
                    linkAliasStore.linkAliasNameDict.Add(linkAlias.name, linkAlias);
                }
                string linkAliasKey = $"{linkAlias.pageId}.{linkAlias.queryStringSuffix}";
                if (!string.IsNullOrEmpty(linkAliasKey) && !linkAliasStore.linkAliasKeyDict.ContainsKey(linkAliasKey)) {
                    linkAliasStore.linkAliasKeyDict.Add(linkAliasKey, linkAlias);
                }
            }
            //
            // -- update cache
            var dependentKeyHastList = new List<CacheKeyHashClass>() { core.cache.createTableDependencyKeyHash(LinkAliasModel.tableMetadata.tableNameLower) };
            core.cache.storeObject(cacheKey, linkAliasStore, dependentKeyHastList, linkAliasStoreDate);
            return linkAliasStore;
        }
        //
        /// <summary>
        /// cache dictionary of LinkAlias by id
        /// </summary>
        public Dictionary<int, LinkAliasModel> linkAliasIdDict {
            get {
                if (linkAliasIdDict_Local != null) { return linkAliasIdDict_Local; }
                LinkAliasStoreModel LinkAlias = getLinkAliasStore();
                linkAliasIdDict_Local = LinkAlias.linkAliasIdDict;
                linkAliasGuidDict_Local = LinkAlias.linkAliasGuidDict;
                linkAliasNameDict_Local = LinkAlias.linkAliasNameDict;
                return linkAliasIdDict_Local;
            }
        }
        private Dictionary<int, LinkAliasModel> linkAliasIdDict_Local;
        //
        /// <summary>
        /// cache dictionary of LinkAlias by name
        /// </summary>
        public Dictionary<string, LinkAliasModel> linkAliasNameDict {
            get {
                if (linkAliasNameDict_Local != null) { return linkAliasNameDict_Local; }
                LinkAliasStoreModel LinkAlias = getLinkAliasStore();
                linkAliasIdDict_Local = LinkAlias.linkAliasIdDict;
                linkAliasGuidDict_Local = LinkAlias.linkAliasGuidDict;
                linkAliasNameDict_Local = LinkAlias.linkAliasNameDict;
                return linkAliasNameDict_Local;
            }
        }
        private Dictionary<string, LinkAliasModel> linkAliasNameDict_Local;
        //
        /// <summary>
        /// cache dictionary of LinkAlias by id
        /// </summary>
        public Dictionary<string, LinkAliasModel> linkAliasGuidDict {
            get {
                if (linkAliasGuidDict_Local != null) { return linkAliasGuidDict_Local; }
                LinkAliasStoreModel LinkAlias = getLinkAliasStore();
                linkAliasIdDict_Local = LinkAlias.linkAliasIdDict;
                linkAliasGuidDict_Local = LinkAlias.linkAliasGuidDict;
                linkAliasNameDict_Local = LinkAlias.linkAliasNameDict;
                return linkAliasGuidDict_Local;
            }
        }
        private Dictionary<string, LinkAliasModel> linkAliasGuidDict_Local;
        //
        /// <summary>
        /// cache dictionary of LinkAlias by key ($"{pageId}.{queryStringSuffix}")
        /// </summary>
        public Dictionary<string, LinkAliasModel> linkAliasKeyDict {
            get {
                if (linkAliasKeyDict_Local != null) { return linkAliasKeyDict_Local; }
                LinkAliasStoreModel LinkAlias = getLinkAliasStore();
                linkAliasIdDict_Local = LinkAlias.linkAliasIdDict;
                linkAliasKeyDict_Local = LinkAlias.linkAliasKeyDict;
                linkAliasNameDict_Local = LinkAlias.linkAliasNameDict;
                return linkAliasKeyDict_Local;
            }
        }
        private Dictionary<string, LinkAliasModel> linkAliasKeyDict_Local;
        //
        //===================================================================================================
        //
        public class ContentStoreModel {
            public Dictionary<int, ContentModel> ContentIdDict { get; set; } = new();
            public Dictionary<string, ContentModel> ContentGuidDict { get; set; } = new(StringComparer.InvariantCultureIgnoreCase);
            public Dictionary<string, ContentModel> ContentNameDict { get; set; } = new(StringComparer.InvariantCultureIgnoreCase);
            public Dictionary<string, ContentModel> ContentKeyDict { get; set; } = new(StringComparer.InvariantCultureIgnoreCase);
        }
        //
        /// <summary>
        /// clear store
        /// </summary>
        public void content_Clear() {
            //
            logger.Trace($"{core.logCommonMessage},CacheRuntime.content_Clear");
            //
            ContentIdDict_Local = null;
            ContentGuidDict_Local = null;
            ContentNameDict_Local = null;
        }
        //
        /// <summary>
        /// load and return the Content dictionaries
        /// </summary>
        /// <returns></returns>
        private ContentStoreModel getContentStore() {
            //
            logger.Trace($"{core.logCommonMessage},CacheRuntime.getContentStore");
            //
            string cacheKey = "ContentStore";
            ContentStoreModel ContentStore = core.cache.getObject<ContentStoreModel>(cacheKey);
            if (ContentStore != null) { return ContentStore; }
            //
            // -- load from db
            core.profiler?.markRebuild("contentStore");
            DateTime saveDate = core.dateTimeNowMonotonic;
            ContentStore = new ContentStoreModel();
            foreach (ContentModel Content in DbBaseModel.createList<ContentModel>(core.cpParent)) {
                if (!ContentStore.ContentIdDict.ContainsKey(Content.id)) {
                    ContentStore.ContentIdDict.Add(Content.id, Content);
                }
                string key = Content.ccguid.ToLowerInvariant();
                if (!string.IsNullOrEmpty(key) && !ContentStore.ContentGuidDict.ContainsKey(key)) {
                    ContentStore.ContentGuidDict.Add(key, Content);
                }
                key = Content.name.ToLowerInvariant();
                if (!string.IsNullOrEmpty(key) && !ContentStore.ContentNameDict.ContainsKey(key)) {
                    ContentStore.ContentNameDict.Add(key, Content);
                }
            }
            //
            // -- update cache
            var dependentKeyHastList = new List<CacheKeyHashClass>() { core.cache.createTableDependencyKeyHash(ContentModel.tableMetadata.tableNameLower) };
            core.cache.storeObject(cacheKey, ContentStore, dependentKeyHastList, saveDate);
            return ContentStore;
        }
        //
        /// <summary>
        /// cache dictionary of Content by id
        /// </summary>
        public Dictionary<int, ContentModel> ContentIdDict {
            get {
                if (ContentIdDict_Local != null) { return ContentIdDict_Local; }
                //
                ContentStoreModel Content = getContentStore();
                ContentIdDict_Local = Content.ContentIdDict;
                ContentGuidDict_Local = Content.ContentGuidDict;
                ContentNameDict_Local = Content.ContentNameDict;
                return ContentIdDict_Local;
            }
        }
        private Dictionary<int, ContentModel> ContentIdDict_Local;
        //
        /// <summary>
        /// cache dictionary of Content by name
        /// </summary>
        public Dictionary<string, ContentModel> ContentNameDict {
            get {
                if (ContentNameDict_Local != null) { return ContentNameDict_Local; }
                ContentStoreModel Content = getContentStore();
                ContentIdDict_Local = Content.ContentIdDict;
                ContentGuidDict_Local = Content.ContentGuidDict;
                ContentNameDict_Local = Content.ContentNameDict;
                return ContentNameDict_Local;
            }
        }
        private Dictionary<string, ContentModel> ContentNameDict_Local;
        //
        /// <summary>
        /// cache dictionary of Content by id
        /// </summary>
        public Dictionary<string, ContentModel> ContentGuidDict {
            get {
                if (ContentGuidDict_Local != null) { return ContentGuidDict_Local; }
                ContentStoreModel Content = getContentStore();
                ContentIdDict_Local = Content.ContentIdDict;
                ContentGuidDict_Local = Content.ContentGuidDict;
                ContentNameDict_Local = Content.ContentNameDict;
                return ContentGuidDict_Local;
            }
        }
        private Dictionary<string, ContentModel> ContentGuidDict_Local;
        //
        public List<FieldTypeEditorAddonModel> fieldEditorAddonList {
            get {
                if (_fieldEditorAddonList != null) { return _fieldEditorAddonList; }
                //
                _fieldEditorAddonList = [];
                try {
                    //
                    // --use the last addon installed that is set to each field
                    {
                        core.db.executeNonQuery("delete  from ccAddonContentFieldTypeRules from ccAddonContentFieldTypeRules r left join ccAggregateFunctions a on a.id=r.addonid where a.id is null");
                        string sql = "select contentfieldtypeid, max(addonId) as editorAddonId from ccAddonContentFieldTypeRules group by contentfieldtypeid";
                        DataTable dt = core.db.executeQuery(sql);
                        foreach (DataRow row in dt.Rows) {
                            _fieldEditorAddonList.Add(new FieldTypeEditorAddonModel {
                                fieldTypeId = GenericController.getInteger(row["contentfieldtypeid"]),
                                editorAddonId = GenericController.getInteger(row["editorAddonId"])
                            });
                        }
                    }
                    //
                    // -- for field types without custom addons, use the addon selected for the field type
                    {
                        string sql = ""
                            + " select"
                            + " t.id as contentfieldtypeid"
                            + " ,t.editorAddonId"
                            + " from ccFieldTypes t"
                            + " left join ccaggregatefunctions a on a.id=t.editorAddonId"
                            + " where (t.active<>0)and(a.active<>0) order by t.id";
                        DataTable dt = core.db.executeQuery(sql);
                        foreach (DataRow dr in dt.Rows) {
                            int fieldTypeId = GenericController.getInteger(dr["contentfieldtypeid"]);
                            _fieldEditorAddonList.Add(new FieldTypeEditorAddonModel {
                                fieldTypeId = fieldTypeId,
                                editorAddonId = GenericController.getInteger(dr["editorAddonId"])
                            });
                        }
                    }
                    return _fieldEditorAddonList;
                } catch (Exception ex) {
                    logger.Error(ex, $"{core.logCommonMessage}");
                    return null;
                }
            }
        }
        private List<FieldTypeEditorAddonModel> _fieldEditorAddonList = null;
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }
}