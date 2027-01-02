
using Contensive.Models.Db;
using Contensive.Processor.Addons.PortalFramework.Models.Db;
using Contensive.Processor.Models.Domain;
using NLog;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
//
namespace Contensive.Processor.Controllers {
    //
    /// <summary>
    /// Uninstall an addon collection. Removes the collection record, its addons,
    /// navigator entries, CDef rules, parent rules, deployed resource files,
    /// Collections.xml entry, and attempts best-effort deletion of the collection folder.
    /// DLLs may be locked by the runtime; the existing orphan cleanup in housekeeping
    /// will remove them after the next app pool recycle.
    /// </summary>
    public static class CollectionUninstallController {
        //
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        //
        //====================================================================================================
        /// <summary>
        /// Uninstall a collection by its guid. Removes database metadata records,
        /// deployed resource files, Collections.xml entry, and attempts to delete
        /// the collection folder. DLLs may remain locked until the process restarts;
        /// housekeeping will clean them up.
        /// </summary>
        public static bool uninstallCollection(CoreController core, string collectionGuid, ref string returnUserError) {
            try {
                if (string.IsNullOrWhiteSpace(collectionGuid)) {
                    returnUserError = "Collection guid is required.";
                    return false;
                }
                //
                // -- find the collection record by guid
                var collection = DbBaseModel.create<AddonCollectionModel>(core.cpParent, collectionGuid);
                if (collection == null) {
                    returnUserError = $"Collection not found for guid [{collectionGuid}].";
                    return false;
                }
                //
                // -- the website and the other processes are told to clear their cache once, when the uninstall ends
                using IDisposable installScope = core.cache.beginInstall();
                //
                logger.Info($"{core.logCommonMessage}, uninstallCollection [{collection.name}], guid [{collectionGuid}], id [{collection.id}]");
                //
                // -- get collection folder config before we delete the db record (needed for file cleanup)
                var collectionFolderConfig = CollectionFolderModel.getCollectionFolderConfig(core, collectionGuid);
                //
                // -- delete deployed resource files (www, cdn, private, layout) using the manifest
                deleteResourceFiles(core, collectionGuid, collectionFolderConfig);
                //
                // -- delete portal features owned by this collection (direct ownership)
                MetadataController.deleteContentRecords(core, PortalFeatureModel.tableMetadata.contentName, $"collectionId={collection.id}");
                //
                // -- delete portal features whose addon belongs to this collection (indirect, covers
                //    existing installs where collectionId was not populated on the portal feature)
                MetadataController.deleteContentRecords(core, PortalFeatureModel.tableMetadata.contentName, $"addonId in (select id from ccAggregateFunctions where collectionId={collection.id})");
                //
                // -- delete addons that belong to this collection
                MetadataController.deleteContentRecords(core, AddonModel.tableMetadata.contentName, $"collectionId={collection.id}");
                //
                // -- delete CDef rules for this collection
                MetadataController.deleteContentRecords(core, AddonCollectionCDefRuleModel.tableMetadata.contentName, $"CollectionID={collection.id}");
                //
                // -- delete parent rules for this collection
                MetadataController.deleteContentRecords(core, AddonCollectionParentRuleModel.tableMetadata.contentName, $"ParentID={collection.id}");
                //
                // -- delete navigator entries installed by this collection
                MetadataController.deleteContentRecords(core, NavigatorEntryModel.tableMetadata.contentName, $"installedbycollectionid={collection.id}");
                //
                // -- delete layouts installed by this collection
                MetadataController.deleteContentRecords(core, LayoutModel.tableMetadata.contentName, $"installedByCollectionId={collection.id}");
                //
                // -- delete page templates installed by this collection
                MetadataController.deleteContentRecords(core, PageTemplateModel.tableMetadata.contentName, $"collectionId={collection.id}");
                //
                // -- delete content fields installed by this collection (before content definitions)
                MetadataController.deleteContentRecords(core, ContentFieldModel.tableMetadata.contentName, $"installedByCollectionId={collection.id}");
                //
                // -- delete content definitions installed by this collection
                MetadataController.deleteContentRecords(core, ContentModel.tableMetadata.contentName, $"installedByCollectionId={collection.id}");
                //
                // -- delete the collection record itself
                DbBaseModel.delete<AddonCollectionModel>(core.cpParent, collection.id);
                //
                // -- remove entry from Collections.xml
                removeCollectionsXmlEntry(core, collectionGuid);
                //
                // -- attempt best-effort deletion of collection folder (DLLs may be locked)
                deleteCollectionFolder(core, collectionGuid, collectionFolderConfig);
                //
                // -- invalidate cache so runtime stops referencing uninstalled addons and assemblies
                core.cache.invalidateAll();
                core.cacheRuntime.clear();
                //
                logger.Info($"{core.logCommonMessage}, uninstallCollection complete [{collection.name}]");
                return true;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                returnUserError = $"Unexpected error uninstalling collection: {ex.Message}";
                return false;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Delete resource files deployed by this collection (www, cdn, private, layout, help).
        /// Uses the ResourceManifestModel saved during installation.
        /// </summary>
        private static void deleteResourceFiles(CoreController core, string collectionGuid, CollectionFolderModel collectionFolderConfig) {
            try {
                if (collectionFolderConfig == null || string.IsNullOrEmpty(collectionFolderConfig.path)) { return; }
                string collectionVersionFolder = AddonController.getPrivateFilesAddonPath() + collectionFolderConfig.path + "\\";
                var manifest = ResourceManifestModel.load(core, collectionVersionFolder);
                if (manifest == null) { return; }
                //
                // -- delete each tracked resource file
                foreach (var entry in manifest.resources) {
                    try {
                        switch (entry.type.ToLowerInvariant()) {
                            case "www":
                            case "layout-www":
                                core.wwwFiles.deleteFile(entry.destinationPath);
                                break;
                            case "private":
                            case "helpfiles":
                            case "layout-private":
                                core.privateFiles.deleteFile(entry.destinationPath);
                                break;
                            case "cdn":
                                core.cdnFiles.deleteFile(entry.destinationPath);
                                break;
                        }
                    } catch (Exception ex) {
                        logger.Warn(ex, $"{core.logCommonMessage}, uninstallCollection, error deleting resource file [{entry.type}::{entry.destinationPath}]");
                    }
                }
                logger.Info($"{core.logCommonMessage}, uninstallCollection, deleted {manifest.resources.Count} resource files for [{collectionGuid}]");
                //
                // -- delete tracked folders in reverse order (deepest first), only if empty
                if (manifest.folders != null) {
                    for (int i = manifest.folders.Count - 1; i >= 0; i--) {
                        var folder = manifest.folders[i];
                        try {
                            FileController fileSystem = folder.type.ToLowerInvariant() switch {
                                "www" or "layout-www" => core.wwwFiles,
                                "private" or "helpfiles" or "layout-private" => core.privateFiles,
                                "cdn" => core.cdnFiles,
                                _ => null
                            };
                            if (fileSystem != null && fileSystem.getFileList(folder.folderPath).Count == 0 && fileSystem.getFolderList(folder.folderPath).Count == 0) {
                                fileSystem.deleteFolder(folder.folderPath);
                            }
                        } catch (Exception ex) {
                            logger.Warn(ex, $"{core.logCommonMessage}, uninstallCollection, error deleting resource folder [{folder.type}::{folder.folderPath}]");
                        }
                    }
                }
            } catch (Exception ex) {
                logger.Warn(ex, $"{core.logCommonMessage}, uninstallCollection, error during resource file cleanup for [{collectionGuid}]");
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Remove the collection entry from Collections.xml by GUID.
        /// </summary>
        private static void removeCollectionsXmlEntry(CoreController core, string collectionGuid) {
            try {
                XmlDocument doc = new XmlDocument();
                try {
                    doc.LoadXml(CollectionFolderModel.getCollectionFolderConfigXml(core));
                } catch (Exception) {
                    return;
                }
                if (!doc.DocumentElement.Name.ToLower(CultureInfo.InvariantCulture).Equals("collectionlist")) { return; }
                //
                // -- find and remove the matching collection node
                var nodesToRemove = new List<XmlNode>();
                foreach (XmlNode collectionNode in doc.DocumentElement.ChildNodes) {
                    if (!collectionNode.Name.ToLower(CultureInfo.InvariantCulture).Equals("collection")) { continue; }
                    string nodeGuid = "";
                    foreach (XmlNode childNode in collectionNode.ChildNodes) {
                        if (childNode.Name.ToLower(CultureInfo.InvariantCulture).Equals("guid")) {
                            nodeGuid = childNode.InnerText;
                            break;
                        }
                    }
                    if (!string.IsNullOrEmpty(nodeGuid) && nodeGuid.Equals(collectionGuid, StringComparison.OrdinalIgnoreCase)) {
                        nodesToRemove.Add(collectionNode);
                    }
                }
                foreach (var node in nodesToRemove) {
                    doc.DocumentElement.RemoveChild(node);
                }
                //
                // -- save the updated Collections.xml
                string collectionFilePath = AddonController.getPrivateFilesAddonPath() + "Collections.xml";
                core.privateFiles.saveFile(collectionFilePath, doc.OuterXml);
                logger.Info($"{core.logCommonMessage}, uninstallCollection, removed Collections.xml entry for [{collectionGuid}]");
            } catch (Exception ex) {
                logger.Warn(ex, $"{core.logCommonMessage}, uninstallCollection, error removing Collections.xml entry for [{collectionGuid}]");
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Attempt to delete the collection folder from private\addons\.
        /// DLLs loaded by the runtime may be locked. If deletion fails, the folder
        /// becomes an orphan and will be cleaned up by housekeeping after the next
        /// app pool recycle when file locks are released.
        /// </summary>
        private static void deleteCollectionFolder(CoreController core, string collectionGuid, CollectionFolderModel collectionFolderConfig) {
            try {
                if (collectionFolderConfig == null || string.IsNullOrEmpty(collectionFolderConfig.path)) { return; }
                //
                // -- the path is like "CollectionName-guid\20261216" (version folder).
                //    derive the collection root folder (parent of all version folders).
                string versionPath = collectionFolderConfig.path;
                int slashPos = versionPath.IndexOf('\\');
                string collectionRootFolder;
                if (slashPos > 0) {
                    collectionRootFolder = versionPath.Substring(0, slashPos);
                } else {
                    collectionRootFolder = versionPath;
                }
                string fullPath = AddonController.getPrivateFilesAddonPath() + collectionRootFolder;
                core.privateFiles.deleteFolder(fullPath);
                logger.Info($"{core.logCommonMessage}, uninstallCollection, deleted collection folder [{fullPath}]");
            } catch (Exception ex) {
                //
                // -- best-effort: DLLs are likely locked. The folder is now an orphan
                //    (no db record, no Collections.xml entry) and will be cleaned up
                //    by OrphanCollectionScanner / AddonFolderClass housekeeping after restart.
                logger.Info($"{core.logCommonMessage}, uninstallCollection, collection folder could not be deleted (DLLs may be locked), will be cleaned up by housekeeping. [{ex.Message}]");
            }
        }
    }
}
