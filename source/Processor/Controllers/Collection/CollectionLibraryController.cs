
using Contensive.Processor.Models.Domain;
using NLog;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Xml;
using static Contensive.Processor.Constants;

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
    public class CollectionLibraryController {
        //
        //====================================================================================================
        /// <summary>
        /// download a collectionZip from the collection library to a privateFilesPath
        /// </summary>
        /// <param name="core"></param>
        /// <param name="tempFilesDownloadPath"></param>
        /// <param name="collectionGuid"></param>
        /// <param name="return_CollectionLastModifiedDate"></param>
        /// <param name="return_ErrorMessage"></param>
        /// <returns></returns>
        internal static bool downloadCollectionFromLibrary(CoreController core, string tempFilesDownloadPath, string collectionGuid, ref DateTime return_CollectionLastModifiedDate, ref ErrorReturnModel return_ErrorMessage) {
            bool result = false;
            try {
                //
                // -- ensure TLS 1.2 is available before any HTTPS request
                HttpController.ensureTls12();
                //
                logger.Info($"{core.logCommonMessage}, downloading collection [" + collectionGuid + "]");
                //
                // Request the Download file for this collection
                XmlDocument Doc = new XmlDocument();
                string URL = "https://support.contensive.com/GetCollection?iv=" + CoreController.codeVersion() + "&guid=" + collectionGuid;
                string errorPrefix = "DownloadCollectionFiles, Error reading the collection library status file from the server for Collection [" + collectionGuid + "], download URL [" + URL + "]. ";
                int downloadRetry = 0;
                int downloadDelay = 2000;
                const int downloadRetryMax = 3;
                Exception lastDownloadException = null;
                do {
                    try {
                        result = true;
                        //
                        // -- pause for a second between fetches to pace the server (<10 hits in 10 seconds)
                        Thread.Sleep(downloadDelay);
                        //
                        // -- download file
                        using (var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(60) }) {
                            using (Stream responseStream = httpClient.GetStreamAsync(URL).Result) {
                                XmlTextReader reader = new XmlTextReader(responseStream);
                                Doc.Load(reader);
                            }
                        }
                        break;
                    } catch (Exception ex) {
                        //
                        // -- download or parse failed, retry with increasing delay
                        downloadDelay += 2000;
                        logger.Error(ex, $"{core.logCommonMessage},{errorPrefix},Download attempt [{downloadRetry + 1}] of [{downloadRetryMax}] failed for collection [{collectionGuid}], URL [{URL}], exception [{ex.Message}]");
                        result = false;
                        lastDownloadException = ex;
                    }
                    downloadRetry += 1;
                } while (downloadRetry < downloadRetryMax);
                if (!result) { return_ErrorMessage.downloadFailed = true; }
                if (result) {
                    //
                    // continue if this download succeeded
                    if (Doc.DocumentElement == null) {
                        //
                        // -- document never loaded successfully after all retries
                        string exDetail = lastDownloadException != null ? lastDownloadException.ToString() : "no exception details available";
                        logger.Error($"{core.logCommonMessage},{errorPrefix},The collection library status file could not be downloaded after [{downloadRetryMax}] retries, URL [{URL}], last exception [{exDetail}]");
                        return_ErrorMessage.errors.Add($"The collection could not be downloaded from the collection library. The request to [{URL}] failed after [{downloadRetryMax}] attempts. Verify your internet connection and that support.contensive.com is reachable.");
                        result = false;
                    } else if (Doc.DocumentElement.Name.ToLowerInvariant() != GenericController.toLCase(DownloadFileRootNode)) {
                        // -- dont exit upgrade. There is nothing the installer can do. Log the issue.
                        logger.Warn($"{core.logCommonMessage},{errorPrefix},The response has a basename [{Doc.DocumentElement.Name}] but [{DownloadFileRootNode}] was expected.");
                        result = true;
                    } else {
                        //
                        // Parse the Download File and download each file into the working folder
                        if (Doc.DocumentElement.ChildNodes.Count == 0) {
                            // -- collection not found in the library. Could be missing, or this site may not have access to non-public collections.
                            logger.Warn($"{core.logCommonMessage},{errorPrefix},The collection library returned an empty response for [{URL}]. The collection may not be public, or the guid may be incorrect, or no valid download was available for this version [{CoreController.codeVersion()}].");
                            return_ErrorMessage.warnings.Add($"The collection [{collectionGuid}] was not found in the collection library. The guid may be incorrect, no valid download may be available for this version [{CoreController.codeVersion()}], or this site may not have access to non-public collections. Ask support to verify the site is whitelisted in Library Authorization.");
                            result = false;
                        } else {
                            //
                            int CollectionFileCnt = 0;
                            foreach (XmlNode metaDataSection in Doc.DocumentElement.ChildNodes) {
                                string ResourceFilename = null;
                                string ResourceLink = null;
                                string CollectionVersion = null;
                                string CollectionFileLink = null;
                                string Collectionname = null;
                                switch (GenericController.toLCase(metaDataSection.Name)) {
                                    case "collection":
                                        //
                                        // Read in the interfaces and save to Add-ons
                                        ResourceFilename = "";
                                        ResourceLink = "";
                                        Collectionname = "";
                                        collectionGuid = "";
                                        CollectionVersion = "";
                                        CollectionFileLink = "";
                                        foreach (XmlNode metaDataInterfaces in metaDataSection.ChildNodes) {
                                            int Pos = 0;
                                            string UserError = null;
                                            switch (GenericController.toLCase(metaDataInterfaces.Name)) {
                                                case "name":
                                                    Collectionname = metaDataInterfaces.InnerText;
                                                    break;
                                                case "help":
                                                    if (!string.IsNullOrWhiteSpace(metaDataInterfaces.InnerText)) {
                                                        core.tempFiles.saveFile(tempFilesDownloadPath + "Collection.hlp", metaDataInterfaces.InnerText);
                                                    }
                                                    break;
                                                case "guid":
                                                    collectionGuid = metaDataInterfaces.InnerText;
                                                    break;
                                                case "lastmodifieddate":
                                                    return_CollectionLastModifiedDate = GenericController.getDate(metaDataInterfaces.InnerText);
                                                    break;
                                                case "version":
                                                    CollectionVersion = metaDataInterfaces.InnerText;
                                                    break;
                                                case "collectionfilelink":
                                                    CollectionFileLink = metaDataInterfaces.InnerText;
                                                    CollectionFileCnt = CollectionFileCnt + 1;
                                                    if (!string.IsNullOrEmpty(CollectionFileLink)) {
                                                        Pos = CollectionFileLink.LastIndexOf("/", StringComparison.InvariantCulture) + 1;
                                                        if ((Pos <= 0) && (Pos < CollectionFileLink.Length)) {
                                                            //
                                                            // Skip this file because the collecion file link has no slash (no file)
                                                            logger.Warn($"{core.logCommonMessage},{errorPrefix},Collection [{Collectionname}] was not installed because the Collection File Link does not point to a valid file [{CollectionFileLink}]");
                                                        } else {
                                                            string CollectionFilePath = tempFilesDownloadPath + CollectionFileLink.Substring(Pos);
                                                            core.tempFiles.saveHttpRequestToFile(CollectionFileLink, CollectionFilePath);
                                                        }
                                                    }
                                                    break;
                                                case "activexdll":
                                                case "resourcelink":
                                                    //
                                                    // save the filenames and download them only if OKtoinstall
                                                    ResourceFilename = "";
                                                    ResourceLink = "";
                                                    foreach (XmlNode ActiveXNode in metaDataInterfaces.ChildNodes) {
                                                        switch (GenericController.toLCase(ActiveXNode.Name)) {
                                                            case "filename":
                                                                ResourceFilename = ActiveXNode.InnerText;
                                                                break;
                                                            case "link":
                                                                ResourceLink = ActiveXNode.InnerText;
                                                                break;
                                                        }
                                                    }
                                                    if (string.IsNullOrEmpty(ResourceLink)) {
                                                        UserError = "There was an error processing a collection in the download file [" + Collectionname + "]. An ActiveXDll node with filename [" + ResourceFilename + "] contained no 'Link' attribute.";
                                                        logger.Warn($"{core.logCommonMessage},{errorPrefix},{UserError}");
                                                    } else {
                                                        if (string.IsNullOrEmpty(ResourceFilename)) {
                                                            //
                                                            // Take Filename from Link
                                                            Pos = ResourceLink.LastIndexOf("/", StringComparison.InvariantCulture) + 1;
                                                            if (Pos != 0) {
                                                                ResourceFilename = ResourceLink.Substring(Pos);
                                                            }
                                                        }
                                                        if (string.IsNullOrEmpty(ResourceFilename)) {
                                                            UserError = "There was an error processing a collection in the download file [" + Collectionname + "]. The ActiveX filename attribute was empty, and the filename could not be read from the link [" + ResourceLink + "].";
                                                            logger.Warn($"{core.logCommonMessage},{errorPrefix},{UserError}");
                                                        } else {
                                                            core.tempFiles.saveHttpRequestToFile(ResourceLink, tempFilesDownloadPath + ResourceFilename);
                                                        }
                                                    }
                                                    break;
                                            }
                                        }
                                        break;
                                }
                            }
                            if (CollectionFileCnt == 0) {
                                logger.Warn($"{core.logCommonMessage},{errorPrefix},The collection was requested and downloaded, but was not installed because the download file did not have a collection root node.");
                            }
                        }
                    }
                    //
                    // -- invalidate cache
                    core.cache.invalidateAll();
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
            return result;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Install a collectionZip from the Collection Library (registry, distribution, etc.)
        /// downloads the collection to a private folder
        /// Calls installCollectionFromCollectionFolder.
        /// </summary>
        /// <param name="core"></param>
        /// <param name="isDependency"></param>
        /// <param name="contextLog"></param>
        /// <param name="collectionGuid"></param>
        /// <param name="return_ErrorMessage"></param>
        /// <param name="IsNewBuild"></param>
        /// <param name="installDependencies"></param>
        /// <param name="nonCriticalErrorList"></param>
        /// <param name="logPrefix"></param>
        /// <param name="collectionsInstalledList"></param>
        /// <returns></returns>
        public static bool installCollectionFromLibrary(CoreController core, bool isDependency, Stack<string> contextLog, string collectionGuid, ref ErrorReturnModel return_ErrorMessage, bool IsNewBuild, bool installDependencies, ref List<string> nonCriticalErrorList, string logPrefix, ref List<string> collectionsInstalledList, bool skipCdefInstall) {
            //
            // -- the website and the other processes are told to clear their cache once, when the outermost install ends
            using IDisposable installScope = core.cache.beginInstall();
            bool UpgradeOK = true;
            try {
                //
                contextLog.Push(MethodInfo.GetCurrentMethod().Name + ", [" + collectionGuid + "]");
                //
                collectionGuid = GenericController.normalizeGuid(collectionGuid);
                if (string.IsNullOrWhiteSpace(collectionGuid)) {
                    logger.Warn($"{core.logCommonMessage}, installCollectionFromRemoteRepo, collectionGuid is null");
                } else if (!collectionsInstalledList.Contains(collectionGuid.ToLower(CultureInfo.InvariantCulture))) {
                    //
                    // Download all files for this collection and build the collection folder(s)
                    string tempFilesDownloadPath = AddonController.getPrivateFilesAddonPath() + Contensive.Processor.Controllers.GenericController.getGUIDNaked() + "\\";
                    core.tempFiles.createPath(tempFilesDownloadPath);
                    //
                    // -- download the collection file into the download path from the collectionGuid provided
                    DateTime CollectionLastModifiedDate = default;
                    if (!CollectionLibraryController.downloadCollectionFromLibrary(core, tempFilesDownloadPath, collectionGuid, ref CollectionLastModifiedDate, ref return_ErrorMessage)) {
                        //
                        // -- download failed, set UpgradeOK false so the caller knows
                        UpgradeOK = false;
                        logger.Warn($"{core.logCommonMessage}, downloadCollectionFromLibrary returned false for collection [{collectionGuid}], error [{return_ErrorMessage}]");
                    } else {
                        //
                        // -- build the collection folders for all collection files in the download path and created a list of collection Guids that need to be installed
                        var collectionsDownloaded = new List<string>();
                        bool installOk = CollectionInstallController.installCollectionsFromTempFolder(core, isDependency, contextLog, tempFilesDownloadPath, ref return_ErrorMessage, ref collectionsInstalledList, IsNewBuild, installDependencies, ref nonCriticalErrorList, logPrefix, true, ref collectionsDownloaded, skipCdefInstall);
                        //
                        // -- the installer lists each collection it found and handled. Not listed means the download had nothing that could be installed
                        bool collectionHandled = collectionsInstalledList.Exists(x => string.Equals(GenericController.normalizeGuid(x), GenericController.normalizeGuid(collectionGuid), StringComparison.OrdinalIgnoreCase));
                        if (!installOk || !collectionHandled) {
                            return_ErrorMessage.installFailed = true;
                            if (!return_ErrorMessage.hasErrors) {
                                //
                                // -- never fail without telling the caller
                                return_ErrorMessage.errors.Add($"The collection [{collectionGuid}] was downloaded but could not be installed. See the log for details.");
                            }
                        }
                    }
                    //
                    // -- delete the temporary install folder
                    core.tempFiles.deleteFolder(tempFilesDownloadPath);
                    //
                    // -- invalidate cache
                    core.cache.invalidateAll();
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            } finally {
                contextLog.Pop();
            }
            return UpgradeOK;
        }
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }
}
