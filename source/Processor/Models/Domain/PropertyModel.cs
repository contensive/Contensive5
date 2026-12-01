
using System;
using System.Collections.Generic;
using System.Data;
using Contensive.Processor.Controllers;
using static Contensive.Processor.Controllers.GenericController;
using System.Globalization;
using NLog;
//
namespace Contensive.Processor.Models.Domain {
    /// <summary>
    /// Manage User, Visit and Visitor properties
    /// </summary>
    //
    public class PropertyModelClass {
        //
        // static logger
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        //
        private readonly CoreController core;
        /// <summary>
        /// Type of properties
        /// </summary>
        public enum PropertyTypeEnum {
            /// <summary>
            /// user properties
            /// </summary>
            user = 0,
            /// <summary>
            /// visit properties
            /// </summary>
            visit = 1,
            /// <summary>
            /// visitor properties
            /// </summary>
            visitor = 2
        }
        /// <summary>
        /// The propertyType for instance of PropertyModel 
        /// </summary>
        private readonly PropertyTypeEnum propertyType;
        /// <summary>
        /// The key used for property references from this instance (visitId, visitorId, or memberId)
        /// </summary>
        private readonly int propertyKeyId;
        //
        //
        // todo change array to dictionary
        private string[,] localCache;
        private KeyPtrController propertyCache_nameIndex;
        private bool localCacheLoaded = false;
        private int localCacheCnt;
        //
        //==============================================================================================
        /// <summary>
        /// constructor
        /// </summary>
        /// <param name="core"></param>
        /// <param name="propertyType"></param>
        /// <remarks></remarks>
        public PropertyModelClass(CoreController core, PropertyTypeEnum propertyType) {
            this.core = core;
            this.propertyType = propertyType;
            propertyKeyId = propertyType switch {
                PropertyTypeEnum.visit => core.session.visit.id,
                PropertyTypeEnum.visitor => core.session.visitor.id,
                PropertyTypeEnum.user => core.session.user.id,
                _ => core.session.user.id,
            };
        }
        //
        //====================================================================================================
        /// <summary>
        /// clear a value from the database
        /// </summary>
        /// <param name="key"></param>
        public void clearProperty(string key) {
            if (string.IsNullOrWhiteSpace(key)) { return; }
            if (propertyKeyId <= 0) { return; }
            //
            // -- clear local cache
            setProperty(key, string.Empty);
            //
            // -- remove from db 
            core.db.executeNonQuery("Delete from ccProperties where (TypeID=@typeId)and(KeyID=@keyId)and(name=@name)", new Dictionary<string, object> { { "@typeId", (int)propertyType }, { "@keyId", propertyKeyId }, { "@name", key } });
        }
        //
        //====================================================================================================
        /// <summary>
        /// set property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <param name="PropertyValue"></param>
        public void setProperty(string propertyName, double PropertyValue) => setProperty(propertyName, PropertyValue.ToString("R"), propertyKeyId);
        //
        //====================================================================================================
        /// <summary>
        /// set property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <param name="PropertyValue"></param>
        public void setProperty(string propertyName, bool PropertyValue) => setProperty(propertyName, PropertyValue.ToString(CultureInfo.InvariantCulture), propertyKeyId);
        //
        //====================================================================================================
        /// <summary>
        /// set property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <param name="PropertyValue"></param>
        public void setProperty(string propertyName, DateTime PropertyValue) => setProperty(propertyName, PropertyValue.ToString(CultureInfo.InvariantCulture), propertyKeyId);
        //
        //====================================================================================================
        /// <summary>
        /// set property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <param name="PropertyValue"></param>
        public void setProperty(string propertyName, int PropertyValue) => setProperty(propertyName, PropertyValue.ToString(CultureInfo.InvariantCulture), propertyKeyId);
        //
        //====================================================================================================
        /// <summary>
        /// set property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <param name="PropertyValue"></param>
        public void setProperty(string propertyName, string PropertyValue) => setProperty(propertyName, PropertyValue, propertyKeyId);
        //
        //====================================================================================================
        /// <summary>
        /// set property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <param name="PropertyValue"></param>
        public void setProperty(string propertyName, object PropertyValue) {
            setProperty(propertyName, Newtonsoft.Json.JsonConvert.SerializeObject(PropertyValue), propertyKeyId);
        }
        //
        //====================================================================================================
        /// <summary>
        /// set property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <param name="propertyValue"></param>
        /// <param name="keyId">keyId is like vistiId, vistorId, userId</param>
        public void setProperty(string propertyName, string propertyValue, int keyId) {
            try {
                if (propertyKeyId <= 0) { return; }
                if (!localCacheLoaded) { loadLocalCache(keyId); }
                int Ptr = -1;
                if (localCacheCnt > 0) { Ptr = propertyCache_nameIndex.getPtr(propertyName); }
                if (Ptr < 0) {
                    //
                    // -- cache miss, create new property
                    Ptr = localCacheCnt;
                    localCacheCnt += 1;
                    string[,] tempVar = new string[3, Ptr + 1];
                    if (localCache != null) {
                        for (int Dimension0 = 0; Dimension0 < localCache.GetLength(0); Dimension0++) {
                            int CopyLength = Math.Min(localCache.GetLength(1), tempVar.GetLength(1));
                            for (int Dimension1 = 0; Dimension1 < CopyLength; Dimension1++) {
                                tempVar[Dimension0, Dimension1] = localCache[Dimension0, Dimension1];
                            }
                        }
                    }
                    localCache = tempVar;
                    localCache[0, Ptr] = propertyName;
                    localCache[1, Ptr] = propertyValue;
                    propertyCache_nameIndex.setPtr(propertyName, Ptr);
                    //
                    // insert a new property record, get the ID back and save it in cache
                    //
                    using (var csData = new CsModel(core)) {
                        if (csData.insert("Properties")) {
                            localCache[2, Ptr] = csData.getText("ID");
                            csData.set("name", propertyName);
                            csData.set("FieldValue", propertyValue);
                            csData.set("TypeID", (int)propertyType);
                            csData.set("KeyID", keyId.ToString());
                        }
                    }
                    return;
                }
                //
                // -- cache hit, return if no change
                if (localCache[1, Ptr] == propertyValue) { return; }
                //
                // -- cache hit, property changed
                localCache[1, Ptr] = propertyValue;
                //
                // -- save to db
                int RecordId = GenericController.getInteger(localCache[2, Ptr]);
                core.db.executeNonQuery("update ccProperties set FieldValue=@fieldValue,ModifiedDate=@modifiedDate where id=@id", new Dictionary<string, object> { { "@fieldValue", propertyValue }, { "@modifiedDate", core.dateTimeNowMockable }, { "@id", RecordId } });
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        public void setProperty(string propertyName, int propertyValue, int keyId)
            => setProperty(propertyName, propertyValue.ToString(CultureInfo.InvariantCulture), keyId);
        //
        public void setProperty(string propertyName, double propertyValue, int keyId)
            => setProperty(propertyName, propertyValue.ToString(CultureInfo.InvariantCulture), keyId);
        //
        public void setProperty(string propertyName, bool propertyValue, int keyId)
            => setProperty(propertyName, propertyValue.ToString(CultureInfo.InvariantCulture), keyId);
        //
        public void setProperty(string propertyName, DateTime propertyValue, int keyId)
            => setProperty(propertyName, propertyValue.ToString(CultureInfo.InvariantCulture), keyId);
        //
        //====================================================================================================
        /// <summary>
        /// get a property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <returns></returns>
        public DateTime getDate(string propertyName) => GenericController.getDate(getText(propertyName, GenericController.getText(DateTime.MinValue), propertyKeyId));
        //
        //====================================================================================================
        /// <summary>
        /// get a property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <param name="defaultValue"></param>
        /// <returns></returns>
        public DateTime getDate(string propertyName, DateTime defaultValue) => GenericController.getDate(getText(propertyName, GenericController.getText(defaultValue), propertyKeyId));
        //
        //====================================================================================================
        /// <summary>
        /// get a property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <returns></returns>
        public double getNumber(string propertyName) => GenericController.getNumber(getText(propertyName, GenericController.getText(0), propertyKeyId));
        //
        //====================================================================================================
        /// <summary>
        /// get a property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <param name="defaultValue"></param>
        /// <returns></returns>
        public double getNumber(string propertyName, double defaultValue) => GenericController.getNumber(getText(propertyName, GenericController.getText(defaultValue), propertyKeyId));
        //
        //====================================================================================================
        /// <summary>
        /// get a property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <returns></returns>
        public bool getBoolean(string propertyName) => GenericController.getBoolean(getText(propertyName, GenericController.getText(false), propertyKeyId));
        //
        //====================================================================================================
        /// <summary>
        /// get a property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <param name="defaultValue"></param>
        /// <returns></returns>
        public bool getBoolean(string propertyName, bool defaultValue) => GenericController.getBoolean(getText(propertyName, GenericController.getText(defaultValue), propertyKeyId));
        //
        //====================================================================================================
        /// <summary>
        /// get an integer property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <returns></returns>
        public int getInteger(string propertyName) => GenericController.getInteger(getText(propertyName, GenericController.getText(0), propertyKeyId));
        //
        //====================================================================================================
        /// <summary>
        /// get an integer property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <param name="defaultValue"></param>
        /// <returns></returns>
        public int getInteger(string propertyName, int defaultValue) => GenericController.getInteger(getText(propertyName, GenericController.getText(defaultValue), propertyKeyId));
        //
        //====================================================================================================
        /// <summary>
        /// get a string property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <returns></returns>
        public string getText(string propertyName) => getText(propertyName, "", propertyKeyId);
        //
        //====================================================================================================
        /// <summary>
        /// get a string property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <param name="defaultValue"></param>
        /// <returns></returns>
        public string getText(string propertyName, string defaultValue) => getText(propertyName, defaultValue, propertyKeyId);
        //
        //====================================================================================================
        /// <summary>
        /// get an object property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <returns></returns>
        public T getObject<T>(string propertyName) {
            return Newtonsoft.Json.JsonConvert.DeserializeObject<T>(getText(propertyName, string.Empty, propertyKeyId));
        }
        //
        //====================================================================================================
        /// <summary>
        /// Page cache (S0 C4): visit property keys core reads on every render (debug, edit flags) that never vary for an eligible visitor
        /// (eligibility excludes debugging and authenticated visits), and csrfToken, which has its own detector in getCsrfToken.
        /// </summary>
        private static readonly HashSet<string> pageCacheExemptVisitKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "AllowDebugging", "AllowAdvancedEditor", "AllowEditing", "AllowTemplateEditing", "AllowQuickEditor", "csrfToken"
        };
        //
        internal static bool isPageCacheExemptKey(PropertyTypeEnum propertyType, string propertyName) {
            return propertyType == PropertyTypeEnum.visit && !string.IsNullOrEmpty(propertyName) && pageCacheExemptVisitKeys.Contains(propertyName);
        }
        //
        //====================================================================================================
        /// <summary>
        /// get a string property
        /// </summary>
        /// <param name="propertyName"></param>
        /// <param name="defaultValue"></param>
        /// <param name="keyId"></param>
        /// <returns></returns>
        public string getText(string propertyName, string defaultValue, int keyId) {
            //
            // -- page cache detector (B3, rows 16 and 20): a user, visitor or visit property read while armed, except the core keys read on every render (S0 C4)
            if (core.doc.pageCacheArmed && !isPageCacheExemptKey(propertyType, propertyName)) {
                core.doc.pageCacheBlock($"{propertyType} property read [{propertyName}]");
            }
            return getTextWithoutPageCacheDetector(propertyName, defaultValue, keyId);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Page cache (F3): read a boolean property for core code whose value never reaches the html, without the page cache detector.
        /// Only for the page trigger flag in PageManagerController (page{id}trigger): it only gates trigger actions (system email,
        /// group add or remove). A page whose trigger has an action is refused by the store rule (PageCachePolicy page chain),
        /// so skipping the detector here can never let a per-visit value into a stored page. Same in observe and on.
        /// </summary>
        internal bool getBooleanWithoutPageCacheDetector(string propertyName, bool defaultValue)
            => GenericController.getBoolean(getTextWithoutPageCacheDetector(propertyName, GenericController.getText(defaultValue), propertyKeyId));
        //
        private string getTextWithoutPageCacheDetector(string propertyName, string defaultValue, int keyId) {
            try {
                string returnString = "";
                if (propertyKeyId <= 0) { return ""; }
                //
                if (!localCacheLoaded) { loadLocalCache(keyId); }
                //
                int Ptr = -1;
                bool Found = false;
                if (localCacheCnt > 0) {
                    Ptr = propertyCache_nameIndex.getPtr(propertyName);
                    if (Ptr >= 0) {
                        returnString = GenericController.getText(localCache[1, Ptr]);
                        Found = true;
                    }
                }
                //
                if (!Found) {
                    returnString = defaultValue;
                    setProperty(propertyName, defaultValue, keyId);
                }
                return returnString;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// delete all properties for this user or visitor or visit
        /// </summary>
        /// <param name="keyId"></param>
        public void deleteAll(int keyId) {
            if (keyId <= 0) { return; }
            core.db.executeNonQuery("Delete from ccProperties where (TypeID=@typeId)and(KeyID=@keyId)", new Dictionary<string, object> { { "@typeId", (int)propertyType }, { "@keyId", keyId } });
        }
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        /// <param name="keyId"></param>
        private void loadLocalCache(int keyId) {
            try {
                //
                propertyCache_nameIndex = new KeyPtrController();
                localCacheCnt = 0;
                localCache = new string[3, 1];
                localCacheLoaded = true;
                //
                // -- invalid key, key represents db id field.
                if (keyId == 0) { return; }
                //
                using DataTable dt = core.db.executeQuery($"select Name,FieldValue,ID from ccProperties where (active<>0)and(TypeID={(int)propertyType})and(KeyID={keyId})");
                if (dt?.Rows == null || dt.Rows.Count == 0) { return; }
                localCache = new string[3, dt.Rows.Count];
                foreach (DataRow dr in dt.Rows) {
                    string Name = GenericController.getText(dr[0]);
                    localCache[0, localCacheCnt] = Name;
                    localCache[1, localCacheCnt] = GenericController.getText(dr[1]);
                    localCache[2, localCacheCnt] = GenericController.getInteger(dr[2]).ToString();
                    propertyCache_nameIndex.setPtr(Name.ToLowerInvariant(), localCacheCnt);
                    localCacheCnt += 1;
                }
                localCacheCnt = dt.Rows.Count;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
    }
}
