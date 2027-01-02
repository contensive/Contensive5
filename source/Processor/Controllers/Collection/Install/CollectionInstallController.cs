
using Contensive.BaseClasses;
using Contensive.Models.Db;
using Contensive.Exceptions;
using Contensive.Processor.Models.Domain;
using NLog;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Xml;
using static Contensive.BaseClasses.CPFileSystemBaseClass;
using static Contensive.Processor.Constants;
using Contensive.Processor.Controllers.Build;

namespace Contensive.Processor.Controllers {
    //
    // install = means everything nessesary
    // buildfolder = means download and build out site
    //
    // todo: rework how adds are installed, this change can be done after weave launch
    // - current addon folder is called local addon folder and not in shared environment /local/addons
    // - add a node to the (local) collection.xml with last collection installation datetime (files added after this starts install)
    // - in private files, new folder with zip files to install /private/collectionInstall
    // - local server checks the list and runs install on new zips, if remote file system, download and install
    // - addon manager just copies zip file into the /private/collectionInstall folder
    //
    // todo -- To make it easy to add code to a site, be able to upload DLL files. Get the class names, find the collection and install in the correct collection folder
    //
    // todo -- Even in collection files, auto discover DLL file classes and create addons out of them. Create/update collections, create collection xml and install.
    //
    //====================================================================================================
    /// <summary>
    /// install addon collections.
    /// </summary>
    public static class CollectionInstallController {
        /// <summary>
        /// class logger initialization
        /// </summary>
        private static readonly Logger logger = NLog.LogManager.GetCurrentClassLogger();
        //
        //======================================================================================================
        /// <summary>
        /// Install the base collection to this applicaiton
        /// create the base collection by zipping the program files folder, then install it
        /// calls installCollectionFromFile
        /// </summary>
        /// <param name="core"></param>
        /// <param name="contextLog">For logging. A list of reasons why this installation was called, the last explaining this call, the one before explain the reason the caller was installed.</param>
        /// <param name="isNewBuild"></param>
        /// <param name="installDependencies"></param>
        /// <param name="nonCriticalErrorList"></param>
        /// <param name="logPrefix"></param>
        /// <param name="collectionsInstalledList">A list of collection guids that are already installed this pass. All collections that install will be added to it. </param>
        public static void installBaseCollection(CoreController core, Stack<string> contextLog, bool isNewBuild, bool installDependencies, ref List<string> nonCriticalErrorList, string logPrefix, List<string> collectionsInstalledList, bool skipCdefInstall) {
            //
            // -- the website and the other processes are told to clear their cache once, when the outermost install ends
            using IDisposable installScope = core.cache.beginInstall();
            try {
                contextLog.Push("installBaseCollection");
                traceContextLog(core, contextLog);
                //
                // -- new build
                const string baseCollectionXmlFilename = "aoBase51.xml";
                string baseCollectionXml = core.programFiles.readFileText(baseCollectionXmlFilename);
                if (string.IsNullOrEmpty(baseCollectionXml)) {
                    //
                    // -- base collection notfound
                    throw new GenericException("installBaseCollection, cannot load base collection [" + core.programFiles.localAbsRootPath + "aoBase51.xml]");
                }
                {
                    //
                    // -- Special Case - must install base collection metadata first because it builds the system that the system needs to do everything else
                    logger.Info($"{core.logCommonMessage}, installBaseCollection, install metadata first to verify system requirements");

                    CollectionInstallMetadataController.installMetaDataMiniCollectionFromXml(core, baseCollectionXml, isNewBuild, installDependencies, true, logPrefix);
                }
                //
                // -- Set appStatus to ok after base collection tables exist but before dependencies install.
                //    The task service gates on appStatus==ok, so this must happen after tables like cctasks
                //    and ccAddonEvents are created (by the metadata install above).
                //    _onInstall addons also need appStatus==ok, and they run later during the full install.
                if (!core.appConfig.appStatus.Equals(AppConfigModel.AppStatusEnum.ok)) {
                    logger.Info($"{core.logCommonMessage}, installBaseCollection, set appStatus ok, base tables verified");
                    core.appConfig.appStatus = AppConfigModel.AppStatusEnum.ok;
                    core.serverConfig.save(core);
                }
                {
                    //
                    // now copy all program files to a temp folder and create a zip (xml plus any resources installed) and install
                    const string baseCollectionZipFilename = "aoBase51.zip";
                    string installTempPath = "installBaseCollection" + GenericController.getRandomInteger() + "\\";
                    try {
                        core.tempFiles.createPath(installTempPath);
                        core.programFiles.copyPath("\\", installTempPath, core.tempFiles);
                        //
                        // -- copy all files from subfolders to root to be compatible with installation system
                        // -- skip McpServer subfolder as it is a standalone self-contained service, not part of the base collection
                        foreach (FolderDetail subFolder in core.tempFiles.getFolderList(installTempPath)) {
                            if (subFolder.Name.Equals("McpServer", StringComparison.OrdinalIgnoreCase)) {
                                core.tempFiles.deleteFolder(installTempPath + subFolder.Name + "\\");
                                continue;
                            }
                            copyTempSubfoldersToRoot(core, installTempPath + subFolder.Name + "\\", installTempPath);
                        }
                        //
                        // -- remove files not needed: dll, exe, config, pdb as they will all be found in the program files path for built in addons
                        foreach (FileDetail file in core.tempFiles.getFileList(installTempPath)) {
                            string filename = file.Name.ToLowerInvariant();
                            if ((filename.right(4) == ".dll") || (filename.right(11) == ".dll.config") || (filename.right(4) == ".exe") || (filename.right(11) == ".exe.config") || (filename.right(4) == ".pdb")) {
                                core.tempFiles.deleteFile(installTempPath + filename);
                            }
                        }
                        core.tempFiles.deleteFile(installTempPath + "ContensiveDbModels.xml");
                        core.tempFiles.deleteFile(installTempPath + "CPBase.xml");
                        core.tempFiles.deleteFile(installTempPath + "Processor.xml");
                        core.tempFiles.deleteFile(installTempPath + "nlog.config");
                        core.tempFiles.deleteFile(installTempPath + "DefaultAspxSite.zip");
                        //
                        core.tempFiles.zipPath(baseCollectionZipFilename, installTempPath);
                        //
                        core.tempFiles.deleteFolder(installTempPath);
                        //
                        string baseCollectionZipPathFilename = installTempPath + baseCollectionZipFilename;
                        core.tempFiles.copyFile(baseCollectionZipFilename, baseCollectionZipPathFilename);
                        core.tempFiles.deleteFile(baseCollectionZipFilename);
                        //
                        ErrorReturnModel installErrorMessage = new();
                        string installedCollectionGuid = "";
                        bool isDependency = false;
                        if (!installCollectionFromTempFile(core, isDependency, contextLog, baseCollectionZipPathFilename, ref installErrorMessage, ref installedCollectionGuid, isNewBuild, installDependencies, ref nonCriticalErrorList, logPrefix, ref collectionsInstalledList, skipCdefInstall)) {
                            //
                            // -- Base collection had errors, but continue with site creation. Individual collection errors are already logged.
                            logger.Warn($"{core.logCommonMessage}, installBaseCollection, installCollectionFromTempFile returned false. Errors: [{installErrorMessage}]. Site creation will continue.");
                            foreach (string error in installErrorMessage.errors) {
                                nonCriticalErrorList.Add(error);
                            }
                            foreach (string warning in installErrorMessage.warnings) {
                                nonCriticalErrorList.Add(warning);
                            }
                        }
                    } catch (Exception ex) {
                        logger.Error(ex, $"{core.logCommonMessage}");
                        throw;
                    } finally {
                        //
                        // -- remove temp folder
                        core.tempFiles.deleteFolder(installTempPath);
                        //
                        // -- invalidate cache
                        core.cache.invalidateAll();
                    }
                }
            } catch (Exception ex) {
                logger.Error($"{core.logCommonMessage}", ex, "installBaseCollection, unexpected exception");
                throw;
            } finally {
                contextLog.Pop();
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Primary collection installation method. 
        /// If collection not already installed during this install, mark it installed and install
        /// </summary>
        /// <param name="core"></param>
        /// <param name="contextLog"></param>
        /// <param name="collectionGuid"></param>
        /// <param name="return_ErrorMessage"></param>
        /// <param name="IsNewBuild"></param>
        /// <param name="installDependencies"></param>
        /// <param name="nonCriticalErrorList"></param>
        /// <param name="logPrefix"></param>
        /// <param name="collectionsInstalledList"></param>
        /// <param name="includeBaseMetaDataInstall"></param>
        /// <param name="collectionsDownloaded">Collections downloaded but not installed yet. Do not need to download them again.</param>
        /// <param name="isDependency"></param>
        /// <returns></returns>
        public static bool installCollectionFromCollectionFolder(CoreController core, bool isDependency, Stack<string> contextLog, string collectionGuid, ref ErrorReturnModel return_ErrorMessage, bool IsNewBuild, bool installDependencies, ref List<string> nonCriticalErrorList, string logPrefix, ref List<string> collectionsInstalledList, bool includeBaseMetaDataInstall, ref List<string> collectionsDownloaded, bool skipCdefInstall, string contextHint = "") {
            //
            // -- the website and the other processes are told to clear their cache once, when the outermost install ends
            using IDisposable installScope = core.cache.beginInstall();
            bool result = false;
            string collectionNameForLog = "";
            try {
                if (string.IsNullOrEmpty(contextHint)) { contextHint = "entry"; }
                //
                contextLog.Push(MethodInfo.GetCurrentMethod().Name + ", [" + collectionGuid + "]");
                traceContextLog(core, contextLog);
                //
                if (collectionsInstalledList.Contains(collectionGuid.ToLower(CultureInfo.InvariantCulture))) {
                    //
                    // -- EXIT, this collection has already been installed during this installation process. Skip and return success
                    logger.Info($"{core.logCommonMessage}, [" + collectionGuid + "] was not installed because it was previously installed during this installation.");
                    return true;
                }
                //
                contextHint = "before-getCollectionFolderConfig";
                var collectionFolderConfig = CollectionFolderModel.getCollectionFolderConfig(core, collectionGuid);
                contextHint = "after-getCollectionFolderConfig";
                if ((collectionFolderConfig == null) || string.IsNullOrEmpty(collectionFolderConfig.path)) {
                    //
                    // -- ERROR, collection folder not found
                    string collectionDisplayName = (collectionFolderConfig != null && !string.IsNullOrEmpty(collectionFolderConfig.name)) ? collectionFolderConfig.name : collectionGuid;
                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [{collectionGuid}], collection folder not found.");
                    return_ErrorMessage.errors.Add($"The collection [{collectionDisplayName}] was not installed because its resource folder could not be found. Try re-downloading the collection from the Add-on Manager or manually uploading the collection zip file.");
                    return false;
                }
                // -- collection folder found, mark it installed to prevent circular installs
                if (!collectionsInstalledList.Contains(collectionGuid.ToLower(CultureInfo.InvariantCulture))) {
                    collectionsInstalledList.Add(collectionGuid.ToLower(CultureInfo.InvariantCulture));
                }
                //
                // Search Local Collection Folder for collection config file (xml file)
                //
                contextHint = "before-build-CollectionVersionFolder";
                string CollectionVersionFolder = AddonController.getPrivateFilesAddonPath() + collectionFolderConfig.path + "\\";
                contextHint = "before-getFileList";
                List<FileDetail> srcFileInfoArray = core.privateFiles.getFileList(CollectionVersionFolder);
                contextHint = "after-getFileList";
                if (srcFileInfoArray.Count == 0) {
                    //
                    // -- EXIT, ERROR, collection folder was empty
                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + collectionGuid + "], collection folder is empty.");
                    return_ErrorMessage.errors.Add($"The collection [{collectionGuid}] was not installed because the folder containing the Add-on's resources was empty [{contextHint}].");
                    return false;
                }
                //
                // collect list of DLL files and add them to the exec files if they were missed
                List<string> assembliesInZip = new();
                foreach (FileDetail file in srcFileInfoArray) {
                    if (file.Extension.ToLowerInvariant() == ".dll") {
                        // -- add files to a list to be included in execfiles. Maintain filename case for unix remove mode
                        if (!assembliesInZip.Contains(file.Name)) {
                            logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + collectionGuid + "], adding DLL from folder[" + file.Name.ToLowerInvariant() + "].");
                            assembliesInZip.Add(file.Name);
                        }
                    }
                }
#if NET
                //
                // -- check for Framework-only DLLs and warn during installation
                // -- also build a map of assembly versions for non-system DLLs
                var dllVersionMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string dllName in assembliesInZip) {
                    string dllFileName = System.IO.Path.GetFileNameWithoutExtension(dllName);
                    //
                    // -- skip System.* and Microsoft.* dependencies (addon author can't control these)
                    if (dllFileName.StartsWith("System.", StringComparison.OrdinalIgnoreCase)) { continue; }
                    if (dllFileName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)) { continue; }
                    //
                    // -- skip known host assemblies
                    if (dllFileName.Equals("CPBase", StringComparison.OrdinalIgnoreCase)) { continue; }
                    if (dllFileName.Equals("Processor", StringComparison.OrdinalIgnoreCase)) { continue; }
                    if (dllFileName.Equals("ContensiveDbModels", StringComparison.OrdinalIgnoreCase)) { continue; }
                    //
                    string dllAbsPath = core.privateFiles.joinPath(core.privateFiles.localAbsRootPath, CollectionVersionFolder) + dllName;
                    if (System.IO.File.Exists(dllAbsPath)) {
                        if (AssemblyMetadataHelper.IsFrameworkOnly(dllAbsPath)) {
                            logger.Warn($"{core.logCommonMessage}, Collection [{collectionGuid}] contains DLL [{dllName}] targeting .NET Framework. This addon may not work in the .NET 9 Core environment. Recompile targeting netstandard2.0.");
                        }
                        string version = AssemblyMetadataHelper.GetAssemblyVersion(dllAbsPath);
                        if (!string.IsNullOrEmpty(version)) {
                            dllVersionMap[dllFileName] = version;
                        }
                    }
                }
#endif
                //
                // -- Process the other files
                contextHint = "stage-1-process-xml-files";
                logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + collectionGuid + "], process xml files.");
                foreach (FileDetail file in srcFileInfoArray) {
                    if (file.Extension == ".xml") {
                        //
                        // -- XML file -- open it to figure out if it is one we can use
                        XmlDocument Doc = new();
                        string CollectionFilename = file.Name;
                        bool loadOK = true;
                        string collectionFileContent = core.privateFiles.readFileText(CollectionVersionFolder + file.Name);
                        try {
                            Doc.LoadXml(collectionFileContent);
                        } catch (Exception ex) {
                            //
                            // error - Need a way to reach the user that submitted the file
                            //
                            string errMsg = "skipping xml file, not valid collection metadata, [" + core.privateFiles.localAbsRootPath + CollectionVersionFolder + file.Name + "]";
                            logger.Error(ex, $"{core.logCommonMessage},{errMsg}");
                            loadOK = false;
                        }
                        if (loadOK) {
                            contextHint = $"after-load-xml-file-{file.Name}";
                            if (Doc.DocumentElement == null) {
                                logger.Error($"{core.logCommonMessage}, XML file [{file.Name}] has null DocumentElement");
                                continue;
                            }
                            if ((Doc.DocumentElement.Name.ToLowerInvariant() == GenericController.toLCase(CollectionFileRootNode)) || (Doc.DocumentElement.Name.ToLowerInvariant() == GenericController.toLCase(CollectionFileRootNodeOld))) {
                                contextHint = $"processing-collection-xml-{file.Name}";
                                //
                                // ---------------------------------------------------------------------------------------------------------------------------------------------------------
                                // Collection File - import from sub so it can be re-entrant
                                // ---------------------------------------------------------------------------------------------------------------------------------------------------------
                                //
                                string CollectionName = XmlController.getXMLAttribute(core, Doc.DocumentElement, "name", "");
                                collectionNameForLog = CollectionName;
                                if (string.IsNullOrEmpty(CollectionName)) {
                                    //
                                    // ----- Error condition -- it must have a collection name
                                    //
                                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], collection has no name");
                                    return_ErrorMessage.errors.Add("The collection was not installed because the collection name in the xml collection file is blank");
                                    return false;
                                }
                                bool CollectionSystem = GenericController.getBoolean(XmlController.getXMLAttribute(core, Doc.DocumentElement, "system", "false"));
                                string collectionOninstalladdonGuid = XmlController.getXMLAttribute(core, Doc.DocumentElement, "onInstallAddonGuid", "");
                                //string dataRecordList = XmlController.getXMLAttribute(core, Doc.DocumentElement, "DataRecordList", "");
                                int Parent_NavId = BuildController.verifyNavigatorEntry(core, new MetadataMiniCollectionModel.MiniCollectionMenuModel {
                                    guid = addonGuidManageAddon,
                                    name = "Manage Add-ons",
                                    adminOnly = false,
                                    developerOnly = false,
                                    newWindow = false,
                                    active = true,
                                }, 0);
                                bool CollectionUpdatable = GenericController.getBoolean(XmlController.getXMLAttribute(core, Doc.DocumentElement, "updatable", "true"));
                                bool CollectionblockNavigatorNode = GenericController.getBoolean(XmlController.getXMLAttribute(core, Doc.DocumentElement, "blockNavigatorNode", "false"));
                                string FileGuid = XmlController.getXMLAttribute(core, Doc.DocumentElement, "guid", CollectionName);
                                if (string.IsNullOrEmpty(FileGuid)) {
                                    FileGuid = CollectionName;
                                }
                                if (collectionGuid.ToLowerInvariant() != GenericController.toLCase(FileGuid)) {
                                    //
                                    //
                                    //
                                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], Collection file contains incorrect GUID, correct GUID [" + collectionGuid.ToLowerInvariant() + "], incorrect GUID in file [" + GenericController.toLCase(FileGuid) + "]");
                                    return_ErrorMessage.errors.Add(" The collection was not installed because the unique number identifying the collection, called the guid, does not match the collection requested.");
                                    return false;
                                }
                                if (string.IsNullOrEmpty(collectionGuid)) {
                                    //
                                    // I hope I do not regret this
                                    //
                                    collectionGuid = CollectionName;
                                }
                                AddonCollectionModel collection = AddonCollectionModel.create<AddonCollectionModel>(core.cpParent, collectionGuid);
                                if ((collection != null) && !CollectionUpdatable) {
                                    //
                                    // -- New collection Not Updateable and collection already exists
                                    string message = "The collection [" + CollectionName + "] was not installed because the new collection is marked not-updateable and the current collection is already installed";
                                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], " + message);
                                    return_ErrorMessage.errors.Add(message);
                                    return true;
                                } else if ((collection != null) && !collection.updatable) {
                                    //
                                    // -- Current collection is not updateable
                                    string message = "The collection [" + CollectionName + "] was not installed because the current collection is marked not-updateable";
                                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], " + message);
                                    return_ErrorMessage.errors.Add(message);
                                    return true;
                                }
                                //
                                // ----------------------------------------------------------------------------------------------------------------------------------
                                logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], stage-1, save resourses and process collection dependencies");
                                // Go through all collection nodes
                                // Process ImportCollection Nodes - so includeaddon nodes will work
                                // these must be processes regardless of the state of this collection in this app
                                // Get Resource file list
                                // ----------------------------------------------------------------------------------------------------------------------------------
                                //
                                string wwwFileList = "";
                                string ContentFileList = "";
                                string ExecFileList = "";
                                string layoutFileList = "";
                                bool collectionIncludesDiagnosticAddon = false;
                                //
                                // -- create resource manifest to track installed resource files
                                var resourceManifest = new ResourceManifestModel {
                                    collectionGuid = collectionGuid,
                                    collectionName = CollectionName,
                                    installedDate = core.dateTimeNowMockable
                                };
                                var trackedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                foreach (XmlNode MetaDataSection in Doc.DocumentElement.ChildNodes) {
                                    switch (MetaDataSection.Name.ToLowerInvariant()) {
                                        case "resource": {
                                                CollectionInstallResourceController.installResourceNode(core, MetaDataSection, CollectionName, collectionGuid, CollectionVersionFolder, resourceManifest, trackedFolders, assembliesInZip, ref wwwFileList, ref ContentFileList, ref ExecFileList, ref layoutFileList);
                                                break;
                                            }
                                        case "getcollection":
                                        case "importcollection": {
                                                //
                                                // Get path to this collection and call into it
                                                //
                                                if (!installDependencies) { continue; }
                                                //
                                                string ChildCollectionName = XmlController.getXMLAttribute(core, MetaDataSection, "name", "");
                                                string ChildCollectionGUId = XmlController.getXMLAttribute(core, MetaDataSection, "guid", MetaDataSection.InnerText);
                                                if (string.IsNullOrEmpty(ChildCollectionGUId)) {
                                                    ChildCollectionGUId = MetaDataSection.InnerText;
                                                }
                                                if (collectionsInstalledList.Contains(ChildCollectionGUId.ToLower(CultureInfo.InvariantCulture))) {
                                                    //
                                                    // circular import detected, this collection is already imported
                                                    //
                                                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], Circular import detected. This collection attempts to import a collection that had previously been imported. A collection can not import itself. The collection is [" + CollectionName + "], GUID [" + collectionGuid + "], pass 1. The collection to be imported is [" + ChildCollectionName + "], GUID [" + ChildCollectionGUId + "]");
                                                } else {
                                                    //
                                                    // -- all included collections should already be installed, because buildfolder is called before call
                                                    contextHint = $"before-recursive-call-dependency-{ChildCollectionGUId}";
                                                    if (!installCollectionFromCollectionFolder(core, true, contextLog, ChildCollectionGUId, ref return_ErrorMessage, IsNewBuild, installDependencies, ref nonCriticalErrorList, logPrefix, ref collectionsInstalledList, false, ref collectionsDownloaded, skipCdefInstall, $"dependency-of-{CollectionName}")) {
                                                        string dependencyDisplay = string.IsNullOrEmpty(ChildCollectionName) ? ChildCollectionGUId : ChildCollectionName;
                                                        return_ErrorMessage.warnings.Add($"The collection [{CollectionName}] installed, but dependency [{dependencyDisplay}] could not be installed. Try installing [{dependencyDisplay}] separately from the Add-on Manager.");
                                                    }
                                                    contextHint = $"after-recursive-call-dependency-{ChildCollectionGUId}";
                                                }
                                                break;
                                            }
                                        default: {
                                                // do nothing
                                                break;
                                            }
                                    }
                                }
                                //
                                // -- any assemblies found in the zip that were not part of the resources section need to be added
                                foreach (string filename in assembliesInZip) {
                                    ExecFileList = ExecFileList + Environment.NewLine + filename;
                                }
                                //
                                // -- auto-install recognized UI zip files that have no Resource node in the XML
                                CollectionInstallResourceController.installRecognizedZipsWithoutResourceNodes(core, CollectionName, collectionGuid, CollectionVersionFolder, Doc, resourceManifest, trackedFolders, assembliesInZip, ref wwwFileList, ref ContentFileList, ref ExecFileList, ref layoutFileList);
                                //
                                // -- validate resource nodes for recognized UI zip files
                                CollectionInstallResourceController.validateResourceNodes(core, CollectionName, collectionGuid, CollectionVersionFolder, Doc);
                                //
                                // -- save the resource manifest and clean up orphaned files from previous version
                                CollectionInstallResourceController.saveManifestAndCleanupOrphans(core, CollectionName, collectionGuid, CollectionVersionFolder, resourceManifest);
                                //
                                // ----------------------------------------------------------------------------------------------------------------------------------
                                contextHint = "stage-2-determine-if-installed";
                                logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [{CollectionName}], stage-2, determine if this collection is already installed");
                                // ----------------------------------------------------------------------------------------------------------------------------------
                                //
                                bool OKToInstall = false;
                                if (collection != null) {
                                    //
                                    // Upgrade addon
                                    //
                                    if (!isDependency) {
                                        logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [{CollectionName}], GUID [{collectionGuid}], Install non-dependency collection.");
                                        OKToInstall = true;
                                    } else if (collectionFolderConfig.lastChangeDate == DateTime.MinValue) {
                                        logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [{CollectionName}], GUID [{collectionGuid}], dependent collection installedDate could not be determined so it will upgrade.");
                                        OKToInstall = true;
                                    } else if (collectionFolderConfig.lastChangeDate > collection.modifiedDate) {
                                        logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [{CollectionName}], GUID [{collectionGuid}], dependent collection is out-of-date and will be upgraded.");
                                        OKToInstall = true;
                                    } else {
                                        logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [{CollectionName}], GUID [{collectionGuid}], dependent collection is up-to-date and will not be upgraded, but all imports in the new version will be checked.");
                                        OKToInstall = false;
                                    }
                                } else {
                                    //
                                    // Install new on this application
                                    //
                                    collection = AddonCollectionModel.addEmpty<AddonCollectionModel>(core.cpParent);
                                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [{CollectionName}], GUID [{collectionGuid}], App does not have this collection so it will be installed.");
                                    OKToInstall = true;
                                }
                                if (!OKToInstall) {
                                    //
                                    // Do not install, but still check all imported collections to see if they need to be installed
                                    // imported collections moved in front this check
                                    //
                                } else {
                                    //
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    contextHint = "stage-3-prepare-import";
                                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], stage-3, prepare to import full collection");
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    //
                                    {
                                        string CollectionHelpLink = "";
                                        foreach (XmlNode metaDataSection in Doc.DocumentElement.ChildNodes) {
                                            if (metaDataSection.Name.ToLowerInvariant() == "helplink") {
                                                //
                                                // only save the first
                                                CollectionHelpLink = metaDataSection.InnerText;
                                                break;
                                            }
                                        }
                                        //
                                        // ----- set or clear all fields
                                        collection.name = CollectionName;
                                        collection.help = "";
                                        collection.ccguid = collectionGuid;
                                        collection.lastChangeDate = collectionFolderConfig.lastChangeDate;
                                        collection.system = CollectionSystem;
                                        collection.updatable = CollectionUpdatable;
                                        collection.blockNavigatorNode = CollectionblockNavigatorNode;
                                        collection.helpLink = CollectionHelpLink;
                                        collection.modifiedDate = DateTime.Now;
                                        //
                                        MetadataController.deleteContentRecords(core, "Add-on Collection CDef Rules", "CollectionID=" + collection.id);
                                        MetadataController.deleteContentRecords(core, "Add-on Collection Parent Rules", "ParentID=" + collection.id);
                                        //
                                        // Store all resource found, new way and compatibility way
                                        //
                                        collection.contentFileList = ContentFileList;
                                        collection.execFileList = ExecFileList;
                                        collection.wwwFileList = wwwFileList;
                                        collection.layoutFileList = layoutFileList;
#if NET
                                        //
                                        // -- resolve assembly version: prefer DLL matching collection name, fall back to first
                                        if (dllVersionMap.Count > 0) {
                                            string collectionNameNormalized = CollectionName.Replace(" ", "").Replace("-", "").Replace("_", "");
                                            if (dllVersionMap.TryGetValue(collectionNameNormalized, out string matchedVersion)) {
                                                collection.assemblyVersion = matchedVersion;
                                            } else {
                                                collection.assemblyVersion = dllVersionMap.Values.First();
                                            }
                                        } else {
                                            collection.assemblyVersion = "";
                                        }
#endif
                                        //
                                        // ----- remove any current navigator nodes installed by the collection previously
                                        //
                                        if (collection.id != 0) {
                                            MetadataController.deleteContentRecords(core, NavigatorEntryModel.tableMetadata.contentName, "installedbycollectionid=" + collection.id);
                                        }
                                        collection.save(core.cpParent);
                                    }
                                    //
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    contextHint = "stage-4-process-schema-metadata";
                                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], stage-4, isolate and process schema-relatednodes (metadata,index,etc)");
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    //
                                    bool isBaseCollection = (baseCollectionGuid.ToLowerInvariant() == collectionGuid.ToLowerInvariant());
                                    if (!skipCdefInstall && (!isBaseCollection || includeBaseMetaDataInstall)) {
                                        //
                                        // -- install cdef nodes (and sql, menu, etc)
                                        string metaDataMiniCollection = "";
                                        foreach (XmlNode metaDataSection in Doc.DocumentElement.ChildNodes) {
                                            switch (metaDataSection.Name.ToLowerInvariant()) {
                                                case "contensivecdef": {
                                                        //
                                                        // old metadata section -- take the inner
                                                        //
                                                        foreach (XmlNode ChildNode in metaDataSection.ChildNodes) {
                                                            metaDataMiniCollection += Environment.NewLine + ChildNode.OuterXml;
                                                        }
                                                        break;
                                                    }
                                                case "cdef":
                                                case "sqlindex":
                                                case "style":
                                                case "styles":
                                                case "stylesheet":
                                                case "adminmenu":
                                                case "menuentry":
                                                case "navigatorentry": {
                                                        //
                                                        // handled by Upgrade class
                                                        metaDataMiniCollection += metaDataSection.OuterXml;
                                                        break;
                                                    }
                                                default: {
                                                        // do nothing
                                                        break;
                                                    }
                                            }
                                        }
                                        //
                                        // -- install metadataMiniCollection
                                        if (!string.IsNullOrEmpty(metaDataMiniCollection)) {
                                            //
                                            // -- Use the upgrade code to import this part
                                            metaDataMiniCollection = "<" + CollectionFileRootNode + " name=\"" + CollectionName + "\" guid=\"" + collectionGuid + "\">" + metaDataMiniCollection + "</" + CollectionFileRootNode + ">";
                                            try {
                                                CollectionInstallMetadataController.installMetaDataMiniCollectionFromXml(core, metaDataMiniCollection, IsNewBuild, installDependencies, isBaseCollection, logPrefix);
                                            } catch (Exception exMetadata) {
                                                throw new Exception($"Error processing schema metadata (CDefs/fields/indexes) for collection [{CollectionName}], guid [{collectionGuid}]. Review CDef and Field elements in the collection XML. Inner error: {exMetadata.Message}", exMetadata);
                                            }
                                            //
                                            // -- Process nodes to save Collection data
                                            XmlDocument NavDoc = new();
                                            loadOK = true;
                                            try {
                                                NavDoc.LoadXml(metaDataMiniCollection);
                                            } catch (Exception ex) {
                                                //
                                                // error - Need a way to reach the user that submitted the file
                                                //
                                                string errMsg = "[" + CollectionName + "], creating navigator entries, there was an error parsing the portion of the collection that contains metadata. Navigator entry creation was aborted. [There was an error reading the Meta data file.]";
                                                logger.Error(ex, $"{core.logCommonMessage},{errMsg}");
                                                return_ErrorMessage.errors.Add(" The collection was not installed because the xml collection file has an error.");
                                                return false;
                                            }
                                            if (loadOK && NavDoc.DocumentElement != null) {
                                                foreach (XmlNode metaDataNode in NavDoc.DocumentElement.ChildNodes) {
                                                    switch (GenericController.toLCase(metaDataNode.Name)) {
                                                        case "cdef": {
                                                                string ContentName = XmlController.getXMLAttribute(core, metaDataNode, "name", "");
                                                                //
                                                                // setup metadata rule
                                                                //
                                                                int ContentId = ContentMetadataModel.getContentId(core, ContentName);
                                                                if (ContentId > 0) {
                                                                    using (var csData = new CsModel(core)) {
                                                                        csData.insert("Add-on Collection CDef Rules");
                                                                        if (csData.ok()) {
                                                                            csData.set("Contentid", ContentId);
                                                                            csData.set("CollectionID", collection.id);
                                                                        }
                                                                    }
                                                                }
                                                                break;
                                                            }
                                                        default: {
                                                                // do nothing
                                                                break;
                                                            }
                                                    }
                                                }
                                            }
                                        }
                                    }
                                    //
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    contextHint = "stage-5-create-data-records";
                                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], stage-5, create data records from data nodes, ignore fields");
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    //
                                    {
                                        if (!skipCdefInstall) {
                                            //List<string> dataRecordList = new();
                                            foreach (XmlNode metaDataSection in Doc.DocumentElement.ChildNodes) {
                                                switch (GenericController.toLCase(metaDataSection.Name)) {
                                                    case "data": {
                                                            //
                                                            // import content
                                                            //   This can only be done with matching guid
                                                            //
                                                            foreach (XmlNode ContentNode in metaDataSection.ChildNodes) {
                                                                if (GenericController.toLCase(ContentNode.Name) == "record") {
                                                                    //
                                                                    // Data.Record node
                                                                    string ContentName = XmlController.getXMLAttribute(core, ContentNode, "content", "");
                                                                    if (string.IsNullOrEmpty(ContentName)) {
                                                                        //
                                                                        // -- bad content name, skip the record
                                                                        logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], install collection file contains a data.record node with a blank content attribute.");
                                                                        result = false;
                                                                        return_ErrorMessage.errors.Add(" Collection file [" + CollectionName + "]  was not fully installed because it contains a data.record node with a blank content attribute. This data was skipped.");
                                                                        continue;
                                                                    }
                                                                    string ContentRecordGuid = XmlController.getXMLAttribute(core, ContentNode, "guid", "");
                                                                    string ContentRecordName = XmlController.getXMLAttribute(core, ContentNode, "name", "");
                                                                    if (string.IsNullOrEmpty(ContentRecordGuid) && string.IsNullOrEmpty(ContentRecordName)) {
                                                                        logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], install collection file contains a data record node with neither guid nor name. It must have either a name or a guid attribute. The content is [" + ContentName + "]");
                                                                        result = false;
                                                                        return_ErrorMessage.errors.Add(" The collection [" + CollectionName + "] was not fully installed because it contains a data record in [" + ContentName + "] with neither name nor guid. This data was skipped.");
                                                                        continue;
                                                                    }
                                                                    //
                                                                    // create or update the record
                                                                    ContentMetadataModel metaData = ContentMetadataModel.createByUniqueName(core, ContentName);
                                                                    if (metaData == null) {
                                                                        logger.Warn($"{core.logCommonMessage}, CollectionName [{CollectionName}], GUID [{collectionGuid}], content definition [{ContentName}] not found while installing data record (recordName [{ContentRecordName}], recordGuid [{ContentRecordGuid}]). Ensure this content definition is included in the collection XML or in a dependency.");
                                                                        return_ErrorMessage.errors.Add($"Data record for content [{ContentName}] could not be installed because the content definition was not found. Record name [{ContentRecordName}], guid [{ContentRecordGuid}].");
                                                                        continue;
                                                                    }
                                                                    using var csData = new CsModel(core);
                                                                    if (metaData.fields.ContainsKey("name") && metaData.fields["name"].uniqueName) {
                                                                        //
                                                                        // -- content's name field requires unique. Insert and update based on name and update guid
                                                                        csData.open(ContentName, "name=" + DbController.encodeSQLText(ContentRecordName), "", false);
                                                                    } else {
                                                                        //
                                                                        // -- insert and update based on guid, and update name
                                                                        csData.open(ContentName, "ccguid=" + DbController.encodeSQLText(ContentRecordGuid), "", false);
                                                                    }
                                                                    if (!csData.ok()) { csData.insert(ContentName); }
                                                                    csData.set("name", string.IsNullOrEmpty(ContentRecordName) ? $"{ContentName} {csData.getInteger("id")}" : ContentRecordName);
                                                                    csData.set("ccguid", string.IsNullOrEmpty(ContentRecordGuid) ? ContentRecordName : ContentRecordGuid);
                                                                    csData.save();
                                                                }
                                                            }
                                                            break;
                                                        }
                                                    default: {
                                                            // do nothing
                                                            break;
                                                        }
                                                }
                                            }
                                        }
                                    }
                                    //
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    contextHint = "stage-6-install-addon-nodes";
                                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], stage-6, install addon nodes, set importcollection relationships");
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    //
                                    foreach (XmlNode metaDataSection in Doc.DocumentElement.ChildNodes) {
                                        switch (GenericController.toLCase(metaDataSection.Name)) {
                                            case "cdef":
                                            case "data":
                                            case "help":
                                            case "resource":
                                            case "helplink": {
                                                    //
                                                    // ignore - processed in previous passes
                                                    break;
                                                }
                                            case "getcollection":
                                            case "importcollection": {
                                                    //
                                                    // processed, but add rule for collection record
                                                    string ChildCollectionGuid = XmlController.getXMLAttribute(core, metaDataSection, "guid", metaDataSection.InnerText);
                                                    if (string.IsNullOrEmpty(ChildCollectionGuid)) {
                                                        ChildCollectionGuid = metaDataSection.InnerText;
                                                    }
                                                    if (!string.IsNullOrEmpty(ChildCollectionGuid)) {
                                                        using (var csData = new CsModel(core)) {
                                                            csData.open("Add-on Collections", "ccguid=" + DbController.encodeSQLText(ChildCollectionGuid), "", false);
                                                            int ChildCollectionId = 0;
                                                            if (csData.ok()) {
                                                                ChildCollectionId = csData.getInteger("id");
                                                            }
                                                            csData.close();
                                                            if (ChildCollectionId != 0) {
                                                                csData.insert("Add-on Collection Parent Rules");
                                                                if (csData.ok()) {
                                                                    csData.set("ParentID", collection.id);
                                                                    csData.set("ChildID", ChildCollectionId);
                                                                }
                                                                csData.close();
                                                            }
                                                        }
                                                    }
                                                    break;
                                                }
                                            case "scriptingmodule":
                                            case "scriptingmodules": {
                                                    result = false;
                                                    return_ErrorMessage.errors.Add(" Collection [" + CollectionName + "] includes a scripting module which is no longer supported. Move scripts to the code tab.");
                                                    return false;
                                                }
                                            case "sharedstyle": {
                                                    result = false;
                                                    return_ErrorMessage.errors.Add(" Collection [" + CollectionName + "] includes a shared style which is no longer supported. Move styles to the default styles tab.");
                                                    return false;
                                                }
                                            case "addon":
                                            case "add-on": {
                                                    //
                                                    // Add-on Node, do part 1 of 2
                                                    //   (include add-on node must be done after all add-ons are installed)
                                                    //
                                                    CollectionInstallAddonController.installNode(core, metaDataSection, "ccguid", collection.id, ref result, ref return_ErrorMessage, ref collectionIncludesDiagnosticAddon);
                                                    if (!result) { return result; }
                                                    break;
                                                }
                                            case "interfaces": {
                                                    //
                                                    // Legacy Interface Node
                                                    //
                                                    foreach (XmlNode metaDataInterfaces in metaDataSection.ChildNodes) {
                                                        CollectionInstallAddonController.installNode(core, metaDataInterfaces, "ccguid", collection.id, ref result, ref return_ErrorMessage, ref collectionIncludesDiagnosticAddon);
                                                        if (!result) { return result; }
                                                    }
                                                    break;
                                                }
                                            case "layout": {
                                                    //
                                                    // -- layouts
                                                    CollectionInstallLayoutController.installNode(core, metaDataSection, collection.id, ref result, ref return_ErrorMessage, ref collectionIncludesDiagnosticAddon);
                                                    if (!result) { return result; }
                                                    break;
                                                }
                                            case "template": {
                                                    //
                                                    // -- template
                                                    CollectionInstallTemplateController.installNode(core, metaDataSection, collection.id, ref result, ref return_ErrorMessage, ref collectionIncludesDiagnosticAddon);
                                                    if (!result) { return result; }
                                                    break;
                                                }
                                            default: {
                                                    // do nothing
                                                    break;
                                                }
                                        }
                                    }
                                    //
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    contextHint = "stage-6b-resolve-editorAddonId";
                                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [{CollectionName}], stage-6b, resolve editorAddonId guids in cdef fields now that addons are installed");
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    //
                                    if (!skipCdefInstall) {
                                        foreach (XmlNode metaDataSection in Doc.DocumentElement.ChildNodes) {
                                            if (!GenericController.toLCase(metaDataSection.Name).Equals("cdef")) { continue; }
                                            string cdefContentName = XmlController.getXMLAttribute(core, metaDataSection, "name", "");
                                            if (string.IsNullOrEmpty(cdefContentName)) { continue; }
                                            int cdefContentId = ContentMetadataModel.getContentId(core, cdefContentName);
                                            if (cdefContentId <= 0) { continue; }
                                            foreach (XmlNode cdefChildNode in metaDataSection.ChildNodes) {
                                                if (!GenericController.toLCase(cdefChildNode.Name).Equals("field")) { continue; }
                                                string editorAddonGuid = XmlController.getXMLAttribute(core, cdefChildNode, "editorAddonId", "");
                                                if (string.IsNullOrEmpty(editorAddonGuid)) { continue; }
                                                int editorAddonId = DbBaseModel.getRecordId<AddonModel>(core.cpParent, editorAddonGuid);
                                                if (editorAddonId <= 0) { continue; }
                                                string fieldName = XmlController.getXMLAttribute(core, cdefChildNode, "name", "");
                                                if (string.IsNullOrEmpty(fieldName)) { continue; }
                                                int fieldId = DbController.getContentFieldId(core, cdefContentId, fieldName.ToLower(CultureInfo.InvariantCulture));
                                                if (fieldId <= 0) { continue; }
                                                core.db.executeNonQuery($"update ccfields set editoraddonid={editorAddonId} where id={fieldId}");
                                            }
                                        }
                                    }
                                    //
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    contextHint = "stage-7-set-addon-dependencies";
                                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], stage-7, set addon dependency relationships");
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    //
                                    foreach (XmlNode collectionNode in Doc.DocumentElement.ChildNodes) {
                                        switch (collectionNode.Name.ToLowerInvariant()) {
                                            case "addon":
                                            case "add-on": {
                                                    //
                                                    // Add-on Node, do part 1, verify the addon in the table with name and guid
                                                    setAddonDependencies(core, CollectionName, collectionNode, core.siteProperties.dataBuildVersion, collection.id, ref result, ref return_ErrorMessage);
                                                    if (!result) { return result; }
                                                    break;
                                                }
                                            case "interfaces": {
                                                    //
                                                    // Legacy Interface Node
                                                    //
                                                    foreach (XmlNode metaDataInterfaces in collectionNode.ChildNodes) {
                                                        setAddonDependencies(core, CollectionName, metaDataInterfaces, core.siteProperties.dataBuildVersion, collection.id, ref result, ref return_ErrorMessage);
                                                        if (!result) { return result; }
                                                    }
                                                    break;
                                                }
                                            default: {
                                                    // do nothing
                                                    break;
                                                }
                                        }
                                    }
                                    //
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    contextHint = "stage-8-process-data-set-fields";
                                    logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], stage-8, process data nodes, set record fields");
                                    // ----------------------------------------------------------------------------------------------------------------------------------
                                    //
                                    if (!skipCdefInstall) {
                                        //
                                        // -- track installed GUIDs per content name across ALL <data> nodes
                                        //    so orphan cleanup runs once after every data record is processed.
                                        var installedGuidsByContent = new Dictionary<string, List<string>>(StringComparer.InvariantCultureIgnoreCase);
                                        //
                                        foreach (XmlNode metaDataSection in Doc.DocumentElement.ChildNodes) {
                                            if (metaDataSection.Name.ToLower().Equals("data")) {
                                                installDataNode(core, collection, metaDataSection, ref return_ErrorMessage, installedGuidsByContent);
                                            }
                                        }
                                        //
                                        // -- remove orphaned data records owned by this collection whose GUIDs
                                        //    are no longer in the collection XML. This handles the case where a
                                        //    data record's GUID is changed (e.g., replacing patterned GUIDs with
                                        //    random ones): the old record stays in the database because nothing
                                        //    matches its GUID, creating a duplicate. For each content definition
                                        //    that has collectionId/installedByCollectionId, delete records stamped
                                        //    with this collection's id whose ccguid is not in the set we installed.
                                        //
                                        foreach (var kvp in installedGuidsByContent) {
                                            string orphanContentName = kvp.Key;
                                            List<string> installedGuids = kvp.Value;
                                            if (installedGuids.Count == 0) { continue; }
                                            ContentMetadataModel orphanMeta = ContentMetadataModel.createByUniqueName(core, orphanContentName);
                                            if (orphanMeta == null) { continue; }
                                            //
                                            // -- determine which FK field this content uses
                                            string collectionFkField = null;
                                            foreach (var fieldKvp in orphanMeta.fields) {
                                                if (fieldKvp.Value.nameLc == "collectionid" || fieldKvp.Value.nameLc == "installedbycollectionid") {
                                                    collectionFkField = fieldKvp.Value.nameLc;
                                                    break;
                                                }
                                            }
                                            if (string.IsNullOrEmpty(collectionFkField)) { continue; }
                                            //
                                            // -- build the NOT IN list of installed GUIDs
                                            string guidNotIn = string.Join(",", installedGuids.Select(g => DbController.encodeSQLText(g)));
                                            string orphanCriteria = $"({collectionFkField}={collection.id})and(ccguid is not null)and(ccguid not in ({guidNotIn}))";
                                            MetadataController.deleteContentRecords(core, orphanContentName, orphanCriteria);
                                        }
                                    }
                                    //
                                    // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                                    contextHint = "verify-navigator-menu-entries";
                                    logger.Info($"{core.logCommonMessage}, verify all navigator menu entries for updated addons");
                                    // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                                    //
                                    if (!skipCdefInstall) {
                                        MetadataMiniCollectionModel Collection = CollectionInstallMetadataController.loadXML(core, collectionFileContent, isBaseCollection, false, IsNewBuild, "");
                                        if (Collection != null && Collection.menus != null) {
                                            foreach (var kvp in Collection.menus) {
                                                BuildController.verifyNavigatorEntry(core, kvp.Value, 0);
                                            }
                                        }
                                    }
                                    //
                                    // --- end of pass
                                }
                                //
                                // -- setup onInstall if included
                                contextHint = "setup-onInstall-addon";
                                int collectionOninstalladdonid = 0;
                                if (!string.IsNullOrWhiteSpace(collectionOninstalladdonGuid)) {
                                    var addon = core.cacheRuntime.addonCache.create(collectionOninstalladdonGuid);
                                    if (addon != null) {
                                        collection.oninstalladdonid = collectionOninstalladdonid;
                                        collection.save(core.cpParent);
                                    }
                                }
                                //
                                // -- test for diagnostic addon, warn if missing
                                if (!collectionIncludesDiagnosticAddon) {
                                    //
                                    // -- log warning. This collection does not have an install addon
                                    logger.Debug(core.logCommonMessage + "," + "Collection does not include a Diagnostic addon, [" + collection.name + "]");
                                }
                                //
                                // -- execute onInstall addon if found
                                if (string.IsNullOrEmpty(collectionOninstalladdonGuid)) {
                                    //
                                    // -- log warning. This collection does not have an install addon
                                    logger.Debug(core.logCommonMessage + ",Collection does not include an install addon, [" + collection.name + "]");
                                } else {
                                    //
                                    // -- install the install addon
                                    contextHint = "execute-onInstall-addon";
                                    var addon = core.cacheRuntime.addonCache.create(collectionOninstalladdonGuid);
                                    if (addon != null) {
                                        var executeContext = new BaseClasses.CPUtilsBaseClass.addonExecuteContext {
                                            addonType = BaseClasses.CPUtilsBaseClass.addonContext.ContextSimple,
                                            errorContextMessage = "calling onInstall Addon [" + addon.name + "] for collection [" + collection.name + "]"
                                        };
                                        core.addon.execute(addon, executeContext);
                                    }
                                }
                                //
                                // -- throw event so registered addons (e.g. help center reindex) can respond
                                EventController.throwEventByName(core, "Addon Collection Installed");
                                //
                                logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder [" + CollectionName + "], upgrade complete, flush cache");
                                //
                                // -- import complete, flush caches
                                core.cache.invalidateAll();
                                result = true;
                            }
                            //
                            // -- invalidate cache
                            core.cache.invalidateAll();
                        }
                    }
                }
            } catch (Exception ex) {
                //
                // Log error and exit with failure. This way any other upgrading will still continue
                string innerMessage = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                logger.Error(ex, $"{core.logCommonMessage}, collection=[{collectionNameForLog}], contextHint=[{contextHint}], collectionGuid=[{collectionGuid}], error=[{innerMessage}]");
                throw new Exception($"installCollectionFromCollectionFolder failed, collection=[{collectionNameForLog}], contextHint=[{contextHint}], collectionGuid=[{collectionGuid}], error=[{innerMessage}]", ex);
            } finally {
                contextLog.Pop();
            }
            return result;
        }
        //
        //======================================================================================================
        /// <summary>
        /// install data node from install file
        /// </summary>
        /// <param name="core"></param>
        /// <param name="dataNode"></param>
        /// <param name="return_ErrorMessage"></param>
        public static void installDataNode(CoreController core, AddonCollectionModel collection, XmlNode dataNode, ref ErrorReturnModel return_ErrorMessage, Dictionary<string, List<string>> installedGuidsByContent) {
            try {
                List<string> dataRecordList = new();
                //
                foreach (XmlNode contentNode in dataNode.ChildNodes) {
                    if (contentNode.Name.ToLowerInvariant() == "record") {
                        //
                        // -- process record node
                        string contentName = XmlController.getXMLAttribute(core, contentNode, "content", "");
                        if (string.IsNullOrEmpty(contentName)) {
                            logger.Info($"{core.logCommonMessage}, installCollectionFromAddonCollectionFolder, install collection file contains a data.record node with a blank content attribute.");
                            return_ErrorMessage.errors.Add("<P>Collection file contains a data.record node with a blank content attribute.</P>");
                            break;
                        }
                        string contentRecordGuid = XmlController.getXMLAttribute(core, contentNode, "guid", "");
                        string contentRecordName = XmlController.getXMLAttribute(core, contentNode, "name", "");
                        if ((!string.IsNullOrEmpty(contentRecordGuid)) || (!string.IsNullOrEmpty(contentRecordName))) {
                            ContentMetadataModel metaData = ContentMetadataModel.createByUniqueName(core, contentName);
                            if (metaData == null) {
                                logger.Warn($"{core.logCommonMessage}, CollectionName [{collection.name}], GUID [{collection.ccguid}], installDataNode, content definition [{contentName}] not found while installing data record (recordName [{contentRecordName}], recordGuid [{contentRecordGuid}]). Ensure this content definition is included in the collection XML or in a dependency.");
                                return_ErrorMessage.errors.Add($"Data record for content [{contentName}] could not be installed because the content definition was not found. Record name [{contentRecordName}], guid [{contentRecordGuid}].");
                                continue;
                            }
                            bool isPageContent = metaData.name.ToLower().Equals("page content");
                            bool pageCopyFilenameNotNull = false;
                            bool pageAddonListNotNull = false;
                            int recordId = 0;
                            using (var csData = new CsModel(core)) {
                                if (!string.IsNullOrEmpty(contentRecordGuid)) {
                                    csData.open(contentName, "ccguid=" + DbController.encodeSQLText(contentRecordGuid), "", false);
                                } else {
                                    csData.open(contentName, "name=" + DbController.encodeSQLText(contentRecordName), "", false);
                                }
                                if (csData.ok()) {
                                    //
                                    // -- if content include collectionId or installedByCollectionId, force to this collection's id
                                    bool addToDataRecordList = true;
                                    foreach (var keyValuePair in metaData.fields) {
                                        if (keyValuePair.Value.nameLc == "collectionid" || keyValuePair.Value.nameLc == "installedbycollectionid") {
                                            addToDataRecordList = false;
                                            csData.set(keyValuePair.Value.nameLc, collection.id);
                                        }
                                    }
                                    //
                                    // -- track installed GUIDs for collection-owned content so orphans can be removed
                                    if (!addToDataRecordList && !string.IsNullOrEmpty(contentRecordGuid)) {
                                        if (!installedGuidsByContent.TryGetValue(contentName, out var guidList)) {
                                            guidList = new List<string>();
                                            installedGuidsByContent[contentName] = guidList;
                                        }
                                        guidList.Add(contentRecordGuid);
                                    }
                                    //
                                    // -- save all the fields to the db record
                                    recordId = csData.getInteger("id");
                                    foreach (XmlNode fieldNode in contentNode.ChildNodes) {
                                        if (fieldNode.Name.ToLowerInvariant() == "field") {
                                            //
                                            // -- verify field is found in the content
                                            string fieldNameLc = XmlController.getXMLAttribute(core, fieldNode, "name", "").ToLowerInvariant();
                                            bool IsFieldFound = false;
                                            CPContentBaseClass.FieldTypeIdEnum fieldTypeId = 0;
                                            int FieldLookupContentId = -1;
                                            ContentFieldMetadataModel fieldMetadata = null;
                                            foreach (var keyValuePair in metaData.fields) {
                                                fieldMetadata = keyValuePair.Value;
                                                if (fieldMetadata.nameLc == fieldNameLc) {
                                                    fieldTypeId = fieldMetadata.fieldTypeId;
                                                    FieldLookupContentId = fieldMetadata.lookupContentId;
                                                    IsFieldFound = true;
                                                    break;
                                                }
                                            }
                                            if (!IsFieldFound) { continue; }
                                            //
                                            // -- skip collectionid or installedbycollectionid. it was set above
                                            if (fieldNameLc == "collectionid" || fieldNameLc == "installedbycollectionid") { continue; }
                                            //
                                            string fieldValue = fieldNode.InnerText;
                                            pageCopyFilenameNotNull |= isPageContent && fieldNameLc.Equals("copyfilename") && !string.IsNullOrWhiteSpace(fieldValue);
                                            pageAddonListNotNull |= isPageContent && fieldNameLc.Equals("addonlist") && !string.IsNullOrWhiteSpace(fieldValue);
                                            switch (fieldTypeId) {
                                                case CPContentBaseClass.FieldTypeIdEnum.AutoIdIncrement:
                                                case CPContentBaseClass.FieldTypeIdEnum.Redirect: {
                                                        //
                                                        // not supported
                                                        break;
                                                    }
                                                case CPContentBaseClass.FieldTypeIdEnum.Lookup: {
                                                        //
                                                        // lookup
                                                        if (FieldLookupContentId != 0) {
                                                            //
                                                            // content lookup
                                                            var lookupContentMetadata = ContentMetadataModel.create(core, FieldLookupContentId);
                                                            if (lookupContentMetadata == null) {
                                                                //
                                                                // lookup not configured
                                                                csData.set(fieldNameLc, 0);
                                                                break;
                                                            }
                                                            csData.set(fieldNameLc, lookupContentMetadata.getRecordId(core, fieldValue));
                                                            break;
                                                        }
                                                        if (!string.IsNullOrEmpty(fieldMetadata.lookupList)) {
                                                            //
                                                            // Lookup list
                                                            csData.set(fieldNameLc, fieldValue);
                                                            break;
                                                        }
                                                        csData.set(fieldNameLc, 0);
                                                        break;
                                                    }
                                                case CPContentBaseClass.FieldTypeIdEnum.ManyToMany: {
                                                        //
                                                        // -- many-to-many
                                                        if (string.IsNullOrEmpty(fieldValue)) {
                                                            //
                                                            // -- no value,no record
                                                            continue;
                                                        }
                                                        //
                                                        // -- find secondary content (record in secondary content with matching guid
                                                        using (var cs = core.cpParent.CSNew()) {
                                                            string secondaryContentName = core.cpParent.Content.GetName(fieldMetadata.manyToManyContentId);
                                                            if (cs.Open(secondaryContentName, "ccGuid=" + core.cpParent.Db.EncodeSQLText(fieldValue), "", false)) {
                                                                //
                                                                // -- find rule record
                                                                using (var csRule = core.cpParent.CSNew()) {
                                                                    string ruleContent = core.cpParent.Content.GetName(fieldMetadata.manyToManyRuleContentId);
                                                                    int secondaryRecordId = cs.GetInteger("id");
                                                                    if (!csRule.Open(ruleContent, $"({fieldMetadata.manyToManyRulePrimaryField}={recordId})and({fieldMetadata.manyToManyRuleSecondaryField}={secondaryRecordId})", "", false)) {
                                                                        //
                                                                        // -- rule record is missing, check the box
                                                                        csRule.Close();
                                                                        csRule.Insert(ruleContent);
                                                                        csRule.SetField(fieldMetadata.manyToManyRulePrimaryField, recordId);
                                                                        csRule.SetField(fieldMetadata.manyToManyRuleSecondaryField, secondaryRecordId);
                                                                        csRule.Save();
                                                                    }
                                                                }
                                                            }
                                                        }
                                                        break;
                                                    }
                                                default: {
                                                        csData.set(fieldNameLc, fieldValue);
                                                        break;
                                                    }
                                            }
                                        }
                                    }
                                    if (addToDataRecordList) {
                                        //
                                        // -- append collection.data RecordList
                                        string dataRow = $"{contentName},{contentRecordGuid}";
                                        if (!dataRecordList.Contains(dataRow)) {
                                            dataRecordList.Add(dataRow);
                                        }
                                    }
                                }
                            }
                            if (isPageContent && pageCopyFilenameNotNull && !pageAddonListNotNull) {
                                PageContentModel page = DbBaseModel.create<PageContentModel>(core.cpParent, recordId);
                                BuildDataMigrationController.convertPageContentToAddonList(core, page);
                            }
                        }
                    }
                }
                //
                if (dataRecordList.Count > 0) {
                    collection.dataRecordList = string.Join(Environment.NewLine, dataRecordList);
                    collection.save(core.cpParent);
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //======================================================================================================
        /// <summary>
        /// Installs all collections found in a source folder. Builds the Collection Folder. Calls installCollectionFromCollectionFolder.
        /// </summary>
        /// <param name="core"></param>
        /// <param name="isDependency"></param>
        /// <param name="contextLog"></param>
        /// <param name="installTempPath"></param>
        /// <param name="return_ErrorMessage"></param>
        /// <param name="collectionsInstalledList">a list of the collections installed to the database during this installation (dependencies etc.). The collections installed are added to this list</param>
        /// <param name="IsNewBuild"></param>
        /// <param name="installDependencies"></param>
        /// <param name="nonCriticalErrorList"></param>
        /// <param name="logPrefix"></param>
        /// <param name="includeBaseMetaDataInstall"></param>
        /// <param name="collectionsDownloaded">List of collections that have been downloaded during this istall pass but have not been installed yet. Do no need to download them again.</param>
        /// <returns></returns>
        public static bool installCollectionsFromTempFolder(CoreController core, bool isDependency, Stack<string> contextLog, string installTempPath, ref ErrorReturnModel return_ErrorMessage, ref List<string> collectionsInstalledList, bool IsNewBuild, bool installDependencies, ref List<string> nonCriticalErrorList, string logPrefix, bool includeBaseMetaDataInstall, ref List<string> collectionsDownloaded, bool skipCdefInstall) {
            //
            // -- the website and the other processes are told to clear their cache once, when the outermost install ends
            using IDisposable installScope = core.cache.beginInstall();
            bool returnSuccess = false;
            try {
                contextLog.Push(MethodInfo.GetCurrentMethod().Name + ", [" + installTempPath + "]");
                traceContextLog(core, contextLog);
                DateTime CollectionLastChangeDate = core.dateTimeNowMockable;
                //
                // -- collectionsToInstall = collections stored in the collection folder that need to be stored in the Db
                var collectionsToInstall = new List<string>();
                var collectionsBuildingFolder = new List<string>();
                if (!CollectionFolderController.buildCollectionFoldersFromCollectionZips(core, contextLog, installTempPath, CollectionLastChangeDate, ref collectionsToInstall, ref return_ErrorMessage, ref collectionsInstalledList, ref collectionsBuildingFolder, installDependencies)) {
                    //
                    // -- BuildLocal had errors, log warning but continue to install whatever was built
                    logger.Warn($"{core.logCommonMessage}, BuildLocalCollectionFolder returned false with Error Message [{return_ErrorMessage}], continuing to install successfully built collections");
                }
                returnSuccess = true;
                foreach (string collectionGuid in collectionsToInstall) {
                    if (!installCollectionFromCollectionFolder(core, isDependency, contextLog, collectionGuid, ref return_ErrorMessage, IsNewBuild, installDependencies, ref nonCriticalErrorList, logPrefix, ref collectionsInstalledList, includeBaseMetaDataInstall, ref collectionsDownloaded, skipCdefInstall, "from-installCollectionsFromTempFolder")) {
                        logger.Warn($"{core.logCommonMessage}, installCollectionFromCollectionFolder returned false for collection [{collectionGuid}] with Error Message [{return_ErrorMessage}]. The installation will continue.");
                        returnSuccess = false;
                        continue;
                    }
                    //
                    // -- invalidate cache
                    core.cache.invalidateAll();
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                returnSuccess = false;
                string errorDetail = ex.Message;
                if (ex.InnerException != null) {
                    errorDetail += $" --> {ex.InnerException.Message}";
                }
                return_ErrorMessage.errors.Add($"There was an unexpected error installing the collection, details [{errorDetail}]");
            } finally {
                contextLog.Pop();
            }
            return returnSuccess;
        }
        //
        //======================================================================================================
        /// <summary>
        /// Installs a collectionZip from a file in tempFiles.
        /// Builds the Collection Folder. 
        /// Calls installCollectionFromCollectionFolder.
        /// </summary>
        /// <param name="skipCdefInstall">if true, skip all cdef during install. </param>
        public static bool installCollectionFromTempFile(CoreController core, bool isDependency, Stack<string> contextLog, string tempPathFilename, ref ErrorReturnModel return_ErrorMessage, ref string return_CollectionGUID, bool IsNewBuild, bool installDependencies, ref List<string> nonCriticalErrorList, string logPrefix, ref List<string> collectionsInstalledList, bool skipCdefInstall) {
            //
            // -- the website and the other processes are told to clear their cache once, when the outermost install ends
            using IDisposable installScope = core.cache.beginInstall();
            bool returnSuccess = true;
            try {
                contextLog.Push(MethodInfo.GetCurrentMethod().Name + ", [" + tempPathFilename + "]");
                traceContextLog(core, contextLog);
                DateTime CollectionLastChangeDate;
                //
                // -- build the collection folder and download/install all collection dependencies, return list collectionsDownloaded
                CollectionLastChangeDate = core.dateTimeNowMockable;
                var collectionsDownloaded = new List<string>();
                var collectionsBuildingFolder = new List<string>();
                if (!CollectionFolderController.buildCollectionFolderFromCollectionZip(core, contextLog, tempPathFilename, CollectionLastChangeDate, ref return_ErrorMessage, ref collectionsDownloaded, ref collectionsInstalledList, ref collectionsBuildingFolder, installDependencies)) {
                    //
                    // -- BuildLocal had errors, continue to install whatever was built but flag the overall result as failed
                    returnSuccess = false;
                    logger.Warn($"{core.logCommonMessage}, BuildLocalCollectionFolder returned false with Error Message [{return_ErrorMessage}], continuing to install successfully built collections");
                }
                if (collectionsDownloaded.Count > 0) {
                    return_CollectionGUID = collectionsDownloaded.First();
                    foreach (var collection in collectionsDownloaded) {
                        if (!installCollectionFromCollectionFolder(core, isDependency, contextLog, collection, ref return_ErrorMessage, IsNewBuild, installDependencies, ref nonCriticalErrorList, logPrefix, ref collectionsInstalledList, true, ref collectionsDownloaded, skipCdefInstall, "from-installCollectionFromTempFile")) {
                            //
                            // -- Collection install failed, log warning and continue
                            returnSuccess = false;
                            logger.Warn($"{core.logCommonMessage}, Collection install failed for [{collection}], UpgradeAllAppsFromLocalCollection returned false with Error Message [{return_ErrorMessage}]. The installation will continue.");
                            continue;
                        }
                    }
                }
                if (returnSuccess) {
                    logger.Info($"{core.logCommonMessage}, Collection(s) installed successfully.");
                }
                //
                // -- invalidate cache
                core.cache.invalidateAll();
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                returnSuccess = false;
                string errorDetail = ex.Message;
                if (ex.InnerException != null) {
                    errorDetail += $" --> {ex.InnerException.Message}";
                }
                return_ErrorMessage.errors.Add($"There was an unexpected error installing the collection, details [{errorDetail}]");
            } finally {
                contextLog.Pop();
            }
            return returnSuccess;
        }
        //
        //======================================================================================================
        /// <summary>
        /// process the include add-on node of the add-on nodes.
        /// this is the second pass, so all add-ons should be added
        /// no errors for missing addones, except the include add-on case
        /// </summary>
        private static void setAddonDependencies(CoreController core, string parentCollectionName, XmlNode AddonNode, string ignore_BuildVersion, int CollectionID, ref bool ReturnUpgradeOK, ref ErrorReturnModel ReturnErrorMessage) {
            try {
                string Basename = GenericController.toLCase(AddonNode.Name);
                if ((Basename == "page") || (Basename == "process") || (Basename == "addon") || (Basename == "add-on")) {
                    string addonName = XmlController.getXMLAttribute(core, AddonNode, "name", "No Name");
                    if (string.IsNullOrEmpty(addonName)) { addonName = "No Name"; }
                    string addonGuid = XmlController.getXMLAttribute(core, AddonNode, "guid", addonName);
                    if (string.IsNullOrEmpty(addonGuid)) { addonGuid = addonName; }
                    string Criteria = "(ccguid=" + DbController.encodeSQLText(addonGuid) + ")";
                    using (var csData = new CsModel(core)) {
                        //
                        //????? dont understand why this code aborted if the addon was found. It should add the dependencies found, remove the ones not found
                        // 
                        if (!csData.open(AddonModel.tableMetadata.contentName, Criteria, "", false)) {
                            //
                            // -- not found by GUID - search by name to update legacy Add-ons or fix Add-ons with incorrect GUIDs
                            csData.close();
                            Criteria = "(name=" + DbController.encodeSQLText(addonName) + ")";
                            if (!csData.open(AddonModel.tableMetadata.contentName, Criteria, "", false)) {
                                //
                                // Could not find add-on, this is an error, but do not abort
                                logger.Error(new GenericException($"{MethodInfo.GetCurrentMethod().Name}, installing collection [{parentCollectionName}], addon [{addonName}] (guid [{addonGuid}]) was not found in the database by guid or name. This addon's dependencies (such as IncludeAddon references) will be skipped. Verify the addon is defined in the collection XML and appears before any addons that depend on it."), $"{core.logCommonMessage}");
                                return;
                            }
                            string existingGuid = csData.getText("ccguid");
                            if (string.IsNullOrEmpty(existingGuid)) {
                                logger.Info($"{core.logCommonMessage}, {MethodInfo.GetCurrentMethod().Name}, addon [{addonName}] found by name with no GUID, updating legacy Add-on");
                            } else {
                                logger.Warn($"{core.logCommonMessage}, {MethodInfo.GetCurrentMethod().Name}, addon [{addonName}] found by name with mismatched GUID (existing [{existingGuid}], expected [{addonGuid}])");
                            }
                        }
                        foreach (XmlNode PageInterface in AddonNode.ChildNodes) {
                            switch (GenericController.toLCase(PageInterface.Name)) {
                                case "includeaddon":
                                case "includeadd-on":
                                case "include addon":
                                case "include add-on": {
                                        //
                                        // -- include add-ons - NOTE - import collections must be run before interfaces, when importing a collectin that will be used for an include
                                        string IncludeAddonName = XmlController.getXMLAttribute(core, PageInterface, "name", "");
                                        string IncludeAddonGuid = XmlController.getXMLAttribute(core, PageInterface, "guid", IncludeAddonName);
                                        int IncludeAddonId = 0;
                                        Criteria = "";
                                        if (!string.IsNullOrEmpty(IncludeAddonGuid)) {
                                            Criteria = "ccguid=" + DbController.encodeSQLText(IncludeAddonGuid);
                                            if (string.IsNullOrEmpty(IncludeAddonName)) {
                                                IncludeAddonName = "Add-on " + IncludeAddonGuid;
                                            }
                                        } else if (!string.IsNullOrEmpty(IncludeAddonName)) {
                                            Criteria = "(name=" + DbController.encodeSQLText(IncludeAddonName) + ")";
                                        }
                                        if (!string.IsNullOrEmpty(Criteria)) {
                                            using (var CS2 = new CsModel(core)) {
                                                CS2.open(AddonModel.tableMetadata.contentName, Criteria, "", false);
                                                if (CS2.ok()) {
                                                    IncludeAddonId = CS2.getInteger("ID");
                                                }
                                            }
                                            //
                                            // -- if GUID lookup failed and we have a name, fall back to name lookup (handles Add-ons with incorrect GUIDs)
                                            if (IncludeAddonId == 0 && !string.IsNullOrEmpty(IncludeAddonGuid) && !string.IsNullOrEmpty(IncludeAddonName)) {
                                                using (var CS2 = new CsModel(core)) {
                                                    CS2.open(AddonModel.tableMetadata.contentName, "(name=" + DbController.encodeSQLText(IncludeAddonName) + ")", "", false);
                                                    if (CS2.ok()) {
                                                        IncludeAddonId = CS2.getInteger("ID");
                                                        string existingGuid = CS2.getText("ccguid");
                                                        logger.Warn($"{core.logCommonMessage}, UpgradeAddFromLocalCollection_InstallAddonNode, include add-on [{IncludeAddonName}] found by name with mismatched GUID (existing [{existingGuid}], expected [{IncludeAddonGuid}])");
                                                    }
                                                }
                                            }
                                            bool AddRule = false;
                                            if (IncludeAddonId == 0) {
                                                string UserError = $"While installing collection [{parentCollectionName}], the add-on [{addonName}] includes add-on [{IncludeAddonName}] which could not be found in the database. Verify the collection that contains [{IncludeAddonName}] has an ImportCollection node in this collection, and if the add-on has been deleted, try reinstalling its collection manually.";
                                                logger.Warn($"{core.logCommonMessage}, UpgradeAddFromLocalCollection_InstallAddonNode, {UserError}");
                                                ReturnUpgradeOK = false;
                                                ReturnErrorMessage.errors.Add($"The add-on [{addonName}] in collection [{parentCollectionName}] includes add-on [{IncludeAddonName}] which could not be found. Verify there is an ImportCollection node for the collection that contains [{IncludeAddonName}]. If the add-on has been deleted, try reinstalling its collection manually.");
                                            } else {
                                                using (var cs3 = new CsModel(core)) {
                                                    AddRule = !cs3.openSql("select ID from ccAddonIncludeRules where Addonid=" + csData.getInteger("id") + " and IncludedAddonID=" + IncludeAddonId);
                                                }
                                            }
                                            if (AddRule) {
                                                using (var cs3 = new CsModel(core)) {
                                                    cs3.insert("Add-on Include Rules");
                                                    if (cs3.ok()) {
                                                        cs3.set("Addonid", csData.getInteger("id"));
                                                        cs3.set("IncludedAddonID", IncludeAddonId);
                                                    }
                                                }
                                            }
                                        }
                                        break;
                                    }
                                default: {
                                        // do nothing
                                        break;
                                    }
                            }
                        }
                    }
                }
                return;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //======================================================================================================
        /// <summary>
        /// log the contextLog stack
        /// ContextLog stack is a tool to trace the collection installation to trace recursion
        /// </summary>
        //
        /// <param name="core"></param>
        /// <param name="contextLog"></param>
        private static void traceContextLog(CoreController core, Stack<string> contextLog) {
            logger.Log(LogLevel.Info, core.logCommonMessage + string.Join("-", contextLog));
        }
        //
        private static void copyTempSubfoldersToRoot(CoreController core, string srcPath, string rootPath) {
            //
            // -- copy files
            foreach (var file in core.tempFiles.getFileList(srcPath)) {
                core.tempFiles.copyFile(srcPath + file.Name, rootPath + file.Name);
            }
            //
            // -- copy subfolders
            foreach (FolderDetail subFolder in core.tempFiles.getFolderList(srcPath)) {
                copyTempSubfoldersToRoot(core, srcPath + subFolder.Name + "\\", rootPath);
            }

        }
    }
}