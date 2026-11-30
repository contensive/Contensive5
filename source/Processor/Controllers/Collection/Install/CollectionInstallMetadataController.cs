
using Contensive.Models.Db;
using Contensive.Exceptions;
using Contensive.Processor.Models.Domain;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using System.Xml;
using static Contensive.Processor.Constants;
using static Contensive.Processor.Controllers.GenericController;
using NLog;
using Contensive.Processor.Controllers.Build;

namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// install addon collections.
    /// </summary>
    public static class CollectionInstallMetadataController {
        //
        // static logger
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        //
        //======================================================================================================
        //
        internal static void installMetaDataMiniCollectionFromXml(CoreController core, string srcXml, bool isNewBuild, bool installDependencies, bool isBaseCollection, string logPrefix) {
            try {
                MetadataMiniCollectionModel newCollection = loadXML(core, srcXml, isBaseCollection, true, isNewBuild, logPrefix);
                installMetaDataMiniCollection_BuildDb(core, isBaseCollection, newCollection, isNewBuild, installDependencies, logPrefix);
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //======================================================================================================
        /// <summary>
        /// create a collection class from a collection xml file, metadata are added to the metadatas in the application collection
        /// Must load before any other Db tables are gauranteed (Model load and CS will fail)
        /// </summary>
        public static MetadataMiniCollectionModel loadXML(CoreController core, string srcCollecionXml, bool isBaseCollection, bool setAllDataChanged, bool IsNewBuild, string logPrefix) {
            var result = new MetadataMiniCollectionModel();
            try {
                if (string.IsNullOrEmpty(srcCollecionXml)) {
                    //
                    // -- empty collection is an error
                    throw (new GenericException("Upgrademetadata_LoadDataToCollection, srcCollectionXml is blank or null"));
                }
                var srcXmlDom = new XmlDocument { XmlResolver = null };
                try {
                    srcXmlDom.LoadXml(srcCollecionXml);
                } catch (Exception ex) {
                    //
                    // -- xml load error
                    string errMsg = "Upgrademetadata_LoadDataToCollection Error reading xml archive";
                    Logger.Error(ex, $"{core.logCommonMessage},{errMsg}");
                    throw new GenericException("Error in Upgrademetadata_LoadDataToCollection, during doc.loadXml()", ex);
                }
                if ((srcXmlDom.DocumentElement.Name.ToLowerInvariant() != CollectionFileRootNode) && (srcXmlDom.DocumentElement.Name.ToLowerInvariant() != "contensivecdef")) {
                    //
                    // -- root node must be collection (or legacy contensivemetadata)
                    logger.Error(new GenericException("the archive file has a syntax error. Application name must be the first node."), $"{core.logCommonMessage}");
                } else {
                    result.isBaseCollection = isBaseCollection;
                    //
                    // Get Collection Name for logs
                    //
                    string collectionName = XmlController.getXMLAttribute(core, srcXmlDom.DocumentElement, "name", "");
                    if (string.IsNullOrEmpty(collectionName)) {
                        logger.Info($"{core.logCommonMessage},Upgrademetadata_LoadDataToCollection, Application: " + core.appConfig.name + ", Collection has no name");
                    }
                    result.name = collectionName;
                    //
                    foreach (XmlNode metaData_NodeWithinLoop in srcXmlDom.DocumentElement.ChildNodes) {
                        string NodeName = toLCase(metaData_NodeWithinLoop.Name);
                        string cdefActiveText = null;
                        switch (NodeName) {
                            case "cdef": {
                                    //
                                    // Content Definitions
                                    //
                                    string contentName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "name", "");
                                    if (string.IsNullOrEmpty(contentName)) {
                                        throw (new GenericException("Collection xml file load includes a content metadata node with no name."));
                                    }
                                    string contentGuid = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "guid", "");
                                    ContentMetadataModel DefaultMetaData = null;
                                    if (!isBaseCollection) {
                                        //
                                        // -- if base collection loaded, attmpt load. Some cases during startup happen before content is available so exceptions should be skipped
                                        if (!string.IsNullOrWhiteSpace(contentGuid)) {
                                            DefaultMetaData = ContentMetadataModel.create(core, contentGuid);
                                        }
                                        if (DefaultMetaData == null && !string.IsNullOrWhiteSpace(contentName)) {
                                            //
                                            // -- guid lookup failed or no guid, fall back to name lookup
                                            DefaultMetaData = ContentMetadataModel.createByUniqueName(core, contentName);
                                        }
                                    }
                                    if (DefaultMetaData == null) {
                                        DefaultMetaData = new ContentMetadataModel {
                                            guid = contentGuid,
                                            name = contentName,
                                            active = true
                                        };
                                    }
                                    //
                                    // ----- Add metadata if not already there
                                    //
                                    if (!result.metaData.ContainsKey(contentName.ToLowerInvariant())) {
                                        result.metaData.Add(contentName.ToLowerInvariant(), new Models.Domain.ContentMetadataModel());
                                    }
                                    //
                                    // Get metadata attributes
                                    //
                                    ContentMetadataModel targetMetaData = result.metaData[contentName.ToLowerInvariant()];
                                    string activeDefaultText = "1";
                                    if (!(DefaultMetaData.active)) {
                                        activeDefaultText = "0";
                                    }
                                    cdefActiveText = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "Active", activeDefaultText);
                                    if (string.IsNullOrEmpty(cdefActiveText)) { cdefActiveText = "1"; }
                                    targetMetaData.active = getBoolean(cdefActiveText);
                                    targetMetaData.activeOnly = true;
                                    //.adminColumns = ?
                                    targetMetaData.adminOnly = XmlController.getXMLAttributeBoolean(core, metaData_NodeWithinLoop, "AdminOnly", DefaultMetaData.adminOnly);
                                    targetMetaData.aliasId = "id";
                                    targetMetaData.aliasName = "name";
                                    targetMetaData.allowAdd = XmlController.getXMLAttributeBoolean(core, metaData_NodeWithinLoop, "AllowAdd", DefaultMetaData.allowAdd);
                                    targetMetaData.allowCalendarEvents = XmlController.getXMLAttributeBoolean(core, metaData_NodeWithinLoop, "AllowCalendarEvents", DefaultMetaData.allowCalendarEvents);
                                    targetMetaData.allowContentChildTool = XmlController.getXMLAttributeBoolean(core, metaData_NodeWithinLoop, "AllowContentChildTool", DefaultMetaData.allowContentChildTool);
                                    targetMetaData.allowContentTracking = XmlController.getXMLAttributeBoolean(core, metaData_NodeWithinLoop, "AllowContentTracking", DefaultMetaData.allowContentTracking);
                                    targetMetaData.allowDelete = XmlController.getXMLAttributeBoolean(core, metaData_NodeWithinLoop, "AllowDelete", DefaultMetaData.allowDelete);
                                    targetMetaData.allowTopicRules = XmlController.getXMLAttributeBoolean(core, metaData_NodeWithinLoop, "AllowTopicRules", DefaultMetaData.allowTopicRules);
                                    targetMetaData.guid = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "guid", DefaultMetaData.guid);
                                    targetMetaData.dataChanged = setAllDataChanged;
                                    targetMetaData.legacyContentControlCriteria = "";
                                    targetMetaData.dataSourceName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "ContentDataSourceName", DefaultMetaData.dataSourceName);
                                    if (string.IsNullOrEmpty(targetMetaData.dataSourceName)) {
                                        // -- fall back to deprecated AuthoringDataSourceName for old collections
                                        targetMetaData.dataSourceName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "AuthoringDataSourceName", DefaultMetaData.dataSourceName);
                                    }
                                    targetMetaData.tableName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "ContentTableName", DefaultMetaData.tableName);
                                    if (string.IsNullOrEmpty(targetMetaData.tableName)) {
                                        // -- fall back to deprecated AuthoringTableName for old collections
                                        targetMetaData.tableName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "AuthoringTableName", DefaultMetaData.tableName);
                                    }
                                    targetMetaData.dataSourceId = 0;
                                    targetMetaData.defaultSortMethod = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "DefaultSortMethod", DefaultMetaData.defaultSortMethod);
                                    if ((targetMetaData.defaultSortMethod == null) || (targetMetaData.defaultSortMethod == "") || (targetMetaData.defaultSortMethod.ToLowerInvariant() == "name")) {
                                        targetMetaData.defaultSortMethod = "By Name";
                                    } else if (GenericController.toLCase(targetMetaData.defaultSortMethod) == "sortorder") {
                                        targetMetaData.defaultSortMethod = "By Alpha Sort Order Field";
                                    } else if (GenericController.toLCase(targetMetaData.defaultSortMethod) == "date") {
                                        targetMetaData.defaultSortMethod = "By Date";
                                    }
                                    targetMetaData.developerOnly = XmlController.getXMLAttributeBoolean(core, metaData_NodeWithinLoop, "DeveloperOnly", DefaultMetaData.developerOnly);
                                    targetMetaData.dropDownFieldList = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "DropDownFieldList", DefaultMetaData.dropDownFieldList);
                                    targetMetaData.editorGroupName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "EditorGroupName", DefaultMetaData.editorGroupName);
                                    targetMetaData.fields = new Dictionary<string, Models.Domain.ContentFieldMetadataModel>();
                                    targetMetaData.iconLink = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "IconLink", DefaultMetaData.iconLink);
                                    targetMetaData.iconHeight = XmlController.getXMLAttributeInteger(core, metaData_NodeWithinLoop, "IconHeight", DefaultMetaData.iconHeight);
                                    targetMetaData.iconWidth = XmlController.getXMLAttributeInteger(core, metaData_NodeWithinLoop, "IconWidth", DefaultMetaData.iconWidth);
                                    targetMetaData.iconSprites = XmlController.getXMLAttributeInteger(core, metaData_NodeWithinLoop, "IconSprites", DefaultMetaData.iconSprites);
                                    targetMetaData.includesAFieldChange = false;
                                    targetMetaData.installedByCollectionGuid = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "installedByCollection", DefaultMetaData.installedByCollectionGuid);
                                    targetMetaData.isBaseContent = isBaseCollection || XmlController.getXMLAttributeBoolean(core, metaData_NodeWithinLoop, "IsBaseContent", false);
                                    targetMetaData.name = contentName;
                                    targetMetaData.parentName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "Parent", DefaultMetaData.parentName);
                                    targetMetaData.whereClause = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "WhereClause", DefaultMetaData.whereClause);
                                    //
                                    // -- navtypeid, a mirror of addon-category
                                    string defaultNavTypeText = "";
                                    string navTypeText = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "NavTypeId", defaultNavTypeText);
                                    if (Enum.TryParse(navTypeText.ToLowerInvariant(), true, out NavTypeIdEnum navType)) {
                                        targetMetaData.navTypeID = (int)navType;
                                    }
                                    //
                                    // -- addoncategoryid, a mirror of addon-category
                                    targetMetaData.addonCategoryText = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "AddonCategoryId", DefaultMetaData.addonCategoryText);
                                    //
                                    targetMetaData.abbreviation = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "abbreviation", DefaultMetaData.abbreviation);
                                    targetMetaData.portalFeatureGuid = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "PortalFeatureGuid", DefaultMetaData.portalFeatureGuid);
                                    //
                                    // -- determine id
                                    targetMetaData.id = DbController.getContentId(core, contentName);
                                    //
                                    // Get metadata field nodes
                                    //
                                    var fieldDocumentOrder = new List<string>();
                                    bool needsEditSortReorder = false;
                                    foreach (XmlNode MetaDataChildNode in metaData_NodeWithinLoop.ChildNodes) {
                                        //
                                        // ----- process metadata Field
                                        //
                                        if (textMatch(MetaDataChildNode.Name, "field")) {
                                            string FieldName = XmlController.getXMLAttribute(core, MetaDataChildNode, "Name", "");
                                            ContentFieldMetadataModel DefaultMetaDataField = null;
                                            //
                                            // try to find field in the defaultmetadata
                                            //
                                            if (DefaultMetaData.fields.ContainsKey(FieldName)) {
                                                DefaultMetaDataField = DefaultMetaData.fields[FieldName];
                                            } else {
                                                DefaultMetaDataField = new Models.Domain.ContentFieldMetadataModel();
                                            }
                                            //
                                            if (!(result.metaData[contentName.ToLowerInvariant()].fields.ContainsKey(FieldName.ToLowerInvariant()))) {
                                                result.metaData[contentName.ToLowerInvariant()].fields.Add(FieldName.ToLowerInvariant(), new Models.Domain.ContentFieldMetadataModel());
                                            }
                                            var metaDataField = result.metaData[contentName.ToLowerInvariant()].fields[FieldName.ToLowerInvariant()];
                                            metaDataField.nameLc = FieldName.ToLowerInvariant();
                                            fieldDocumentOrder.Add(FieldName.ToLowerInvariant());
                                            string cdefFieldActiveText = XmlController.getXMLAttribute(core, MetaDataChildNode, "Active", "");
                                            metaDataField.active = string.IsNullOrEmpty(cdefFieldActiveText) ? true : getBoolean(cdefFieldActiveText);
                                            //
                                            // Convert Field Descriptor (text) to field type (integer)
                                            //
                                            string defaultFieldTypeName = ContentFieldMetadataModel.getFieldTypeNameFromFieldTypeId(core, DefaultMetaDataField.fieldTypeId);
                                            string fieldTypeName = XmlController.getXMLAttribute(core, MetaDataChildNode, "FieldType", defaultFieldTypeName);
                                            //
                                            // -- if fieldType is not provided, default to "text"
                                            if (string.IsNullOrEmpty(fieldTypeName)) {
                                                fieldTypeName = "text";
                                            }
                                            metaDataField.fieldTypeId = core.db.getFieldTypeIdFromFieldTypeName(fieldTypeName);
                                            //
                                            // -- editSortPriority: read as string to detect blank/missing attribute
                                            //
                                            string editSortPriorityText = XmlController.getXMLAttribute(core, MetaDataChildNode, "EditSortPriority", "");
                                            if (!string.IsNullOrEmpty(editSortPriorityText)) {
                                                metaDataField.editSortPriority = getInteger(editSortPriorityText);
                                            } else {
                                                //
                                                // -- attribute is blank/missing, mark for auto-assignment after all fields are read
                                                //
                                                metaDataField.editSortPriority = 0;
                                                needsEditSortReorder = true;
                                            }
                                            string cdefFieldAuthorableText = XmlController.getXMLAttribute(core, MetaDataChildNode, "Authorable", "");
                                            metaDataField.authorable = string.IsNullOrEmpty(cdefFieldAuthorableText) ? true : getBoolean(cdefFieldAuthorableText);
                                            string caption = XmlController.getXMLAttribute(core, MetaDataChildNode, "Caption", DefaultMetaDataField.caption);
                                            //
                                            // -- if caption is not provided, default to the field name
                                            if (string.IsNullOrEmpty(caption)) {
                                                caption = FieldName;
                                            }
                                            metaDataField.caption = caption;
                                            metaDataField.defaultValue = XmlController.getXMLAttribute(core, MetaDataChildNode, "DefaultValue", DefaultMetaDataField.defaultValue);
                                            metaDataField.notEditable = XmlController.getXMLAttributeBoolean(core, MetaDataChildNode, "NotEditable", DefaultMetaDataField.notEditable);
                                            metaDataField.indexColumn = XmlController.getXMLAttributeInteger(core, MetaDataChildNode, "IndexColumn", DefaultMetaDataField.indexColumn);
                                            metaDataField.indexWidth = XmlController.getXMLAttribute(core, MetaDataChildNode, "IndexWidth", DefaultMetaDataField.indexWidth);
                                            metaDataField.indexSortOrder = XmlController.getXMLAttributeInteger(core, MetaDataChildNode, "IndexSortOrder", DefaultMetaDataField.indexSortOrder);
                                            metaDataField.redirectId = XmlController.getXMLAttribute(core, MetaDataChildNode, "RedirectId", DefaultMetaDataField.redirectId);
                                            metaDataField.redirectPath = XmlController.getXMLAttribute(core, MetaDataChildNode, "RedirectPath", DefaultMetaDataField.redirectPath);
                                            metaDataField.htmlContent = XmlController.getXMLAttributeBoolean(core, MetaDataChildNode, "HTMLContent", DefaultMetaDataField.htmlContent);
                                            metaDataField.uniqueName = XmlController.getXMLAttributeBoolean(core, MetaDataChildNode, "UniqueName", DefaultMetaDataField.uniqueName);
                                            metaDataField.password = XmlController.getXMLAttributeBoolean(core, MetaDataChildNode, "Password", DefaultMetaDataField.password);
                                            metaDataField.adminOnly = XmlController.getXMLAttributeBoolean(core, MetaDataChildNode, "AdminOnly", DefaultMetaDataField.adminOnly);
                                            metaDataField.developerOnly = XmlController.getXMLAttributeBoolean(core, MetaDataChildNode, "DeveloperOnly", DefaultMetaDataField.developerOnly);
                                            metaDataField.readOnly = XmlController.getXMLAttributeBoolean(core, MetaDataChildNode, "ReadOnly", DefaultMetaDataField.readOnly);
                                            metaDataField.required = XmlController.getXMLAttributeBoolean(core, MetaDataChildNode, "Required", DefaultMetaDataField.required);
                                            metaDataField.rssTitleField = XmlController.getXMLAttributeBoolean(core, MetaDataChildNode, "RSSTitle", DefaultMetaDataField.rssTitleField);
                                            metaDataField.rssDescriptionField = XmlController.getXMLAttributeBoolean(core, MetaDataChildNode, "RSSDescriptionField", DefaultMetaDataField.rssDescriptionField);
                                            string memberSelectGroup = XmlController.getXMLAttribute(core, MetaDataChildNode, "MemberSelectGroup", "");
                                            if (!string.IsNullOrEmpty(memberSelectGroup)) {
                                                metaDataField.memberSelectGroupName_set(core, memberSelectGroup);
                                            } else {
                                                // -- allow typo where "memberselectgroupid" is set to the name
                                                memberSelectGroup = XmlController.getXMLAttribute(core, MetaDataChildNode, "MemberSelectGroupId", "");
                                                if (!string.IsNullOrEmpty(memberSelectGroup) && (memberSelectGroup != "0") && getInteger(memberSelectGroup) == 0) {
                                                    logger.Warn($"{core.logCommonMessage}, CollectionInstallMetadataController.loadXML, error in collection file [{collectionName}], the content field [{targetMetaData.name}.{DefaultMetaDataField.nameLc}], attribute name 'MemberSelectGroupId' should be 'MemberSelectGroup'");
                                                    metaDataField.memberSelectGroupName_set(core, memberSelectGroup);
                                                }
                                            }
                                            metaDataField.editTabName = XmlController.getXMLAttribute(core, MetaDataChildNode, "EditTab", DefaultMetaDataField.editTabName);
                                            metaDataField.editGroupName = XmlController.getXMLAttribute(core, MetaDataChildNode, "EditGroup", DefaultMetaDataField.editGroupName);
                                            metaDataField.scramble = XmlController.getXMLAttributeBoolean(core, MetaDataChildNode, "Scramble", DefaultMetaDataField.scramble);
                                            metaDataField.lookupList = XmlController.getXMLAttribute(core, MetaDataChildNode, "LookupList", DefaultMetaDataField.lookupList);
                                            metaDataField.manyToManyRulePrimaryField = XmlController.getXMLAttribute(core, MetaDataChildNode, "ManyToManyRulePrimaryField", DefaultMetaDataField.manyToManyRulePrimaryField);
                                            metaDataField.manyToManyRuleSecondaryField = XmlController.getXMLAttribute(core, MetaDataChildNode, "ManyToManyRuleSecondaryField", DefaultMetaDataField.manyToManyRuleSecondaryField);
                                            metaDataField.set_lookupContentName(core, XmlController.getXMLAttribute(core, MetaDataChildNode, "LookupContent", DefaultMetaDataField.get_lookupContentName(core)));
                                            // isbase should be set if the base file is loading, regardless of the state of any isBaseField attribute -- which will be removed later
                                            // case 1 - when the application collection is loaded from the exported xml file, isbasefield must follow the export file although the data is not the base collection
                                            // case 2 - when the base file is loaded, all fields must include the attribute
                                            metaDataField.isBaseField = XmlController.getXMLAttributeBoolean(core, MetaDataChildNode, "IsBaseField", false) || isBaseCollection;
                                            metaDataField.set_redirectContentName(core, XmlController.getXMLAttribute(core, MetaDataChildNode, "RedirectContent", DefaultMetaDataField.get_redirectContentName(core)));
                                            metaDataField.set_manyToManyContentName(core, XmlController.getXMLAttribute(core, MetaDataChildNode, "ManyToManyContent", DefaultMetaDataField.get_manyToManyContentName(core)));
                                            metaDataField.set_manyToManyRuleContentName(core, XmlController.getXMLAttribute(core, MetaDataChildNode, "ManyToManyRuleContent", DefaultMetaDataField.get_manyToManyRuleContentName(core)));
                                            metaDataField.installedByCollectionGuid = XmlController.getXMLAttribute(core, MetaDataChildNode, "installedByCollectionId", DefaultMetaDataField.installedByCollectionGuid);
                                            metaDataField.editorAddonGuid = XmlController.getXMLAttribute(core, MetaDataChildNode, "editorAddonId", DefaultMetaDataField.editorAddonGuid);
                                            metaDataField.textLength = XmlController.getXMLAttributeInteger(core, MetaDataChildNode, "TextLength", DefaultMetaDataField.textLength);
                                            metaDataField.deprecated = XmlController.getXMLAttributeBoolean(core, MetaDataChildNode, "Deprecated", DefaultMetaDataField.deprecated);
                                            metaDataField.id = DbController.getContentFieldId(core, targetMetaData.id, metaDataField.nameLc);
                                            metaDataField.dataChanged = setAllDataChanged;
                                            //
                                            // ----- handle child nodes (help node)
                                            //
                                            metaDataField.helpCustom = "";
                                            metaDataField.helpDefault = "";
                                            foreach (XmlNode FieldChildNode in MetaDataChildNode.ChildNodes) {
                                                //
                                                // ----- process metadata Field
                                                //
                                                if (textMatch(FieldChildNode.Name, "HelpDefault")) {
                                                    metaDataField.helpDefault = FieldChildNode.InnerText;
                                                }
                                                if (textMatch(FieldChildNode.Name, "HelpCustom")) {
                                                    metaDataField.helpCustom = FieldChildNode.InnerText;
                                                }
                                                metaDataField.helpChanged = setAllDataChanged;
                                            }
                                        }
                                    }
                                    //
                                    // -- auto-assign editSortPriority for fields that had blank/missing attributes
                                    //
                                    if (needsEditSortReorder) {
                                        var contentFields = result.metaData[contentName.ToLowerInvariant()].fields;
                                        //
                                        // -- collect explicit values and positions of blanks in document order
                                        //
                                        var priorities = new List<(string fieldNameLc, int priority, bool isExplicit)>();
                                        foreach (string fieldNameLc in fieldDocumentOrder) {
                                            if (contentFields.ContainsKey(fieldNameLc)) {
                                                var f = contentFields[fieldNameLc];
                                                bool isExplicit = f.editSortPriority > 0;
                                                priorities.Add((fieldNameLc, f.editSortPriority, isExplicit));
                                            }
                                        }
                                        //
                                        // -- fill in blank priorities by finding a value between previous and next explicit values
                                        //
                                        bool collisionDetected = false;
                                        for (int i = 0; i < priorities.Count; i++) {
                                            if (!priorities[i].isExplicit) {
                                                //
                                                // -- find previous value (explicit or already computed)
                                                //
                                                int prevValue = (i > 0) ? priorities[i - 1].priority : 0;
                                                //
                                                // -- find next explicit value
                                                //
                                                int nextValue = 0;
                                                for (int n = i + 1; n < priorities.Count; n++) {
                                                    if (priorities[n].isExplicit) {
                                                        nextValue = priorities[n].priority;
                                                        break;
                                                    }
                                                }
                                                //
                                                // -- count remaining consecutive blanks from here to next explicit
                                                //
                                                int blanksRemaining = 0;
                                                for (int b = i; b < priorities.Count && !priorities[b].isExplicit; b++) {
                                                    blanksRemaining++;
                                                }
                                                //
                                                // -- calculate the value for this blank
                                                //
                                                if (nextValue > 0 && (nextValue - prevValue) > blanksRemaining) {
                                                    //
                                                    // -- there is room between prev and next, interpolate
                                                    //
                                                    int step = (nextValue - prevValue) / (blanksRemaining + 1);
                                                    if (step < 1) { step = 1; }
                                                    int newValue = prevValue + step;
                                                    priorities[i] = (priorities[i].fieldNameLc, newValue, false);
                                                } else if (nextValue == 0) {
                                                    //
                                                    // -- no next explicit value, assign prevValue + 100
                                                    //
                                                    priorities[i] = (priorities[i].fieldNameLc, prevValue + 100, false);
                                                } else {
                                                    //
                                                    // -- not enough room between prev and next, need full reorder
                                                    //
                                                    collisionDetected = true;
                                                    break;
                                                }
                                            } else {
                                                //
                                                // -- explicit value: check it is not out of order vs. previous
                                                //
                                                if (i > 0 && priorities[i].priority <= priorities[i - 1].priority) {
                                                    collisionDetected = true;
                                                    break;
                                                }
                                            }
                                        }
                                        if (collisionDetected) {
                                            //
                                            // -- reorder all fields in document order with spacing of 100
                                            //
                                            for (int i = 0; i < priorities.Count; i++) {
                                                priorities[i] = (priorities[i].fieldNameLc, (i + 1) * 100, priorities[i].isExplicit);
                                            }
                                        }
                                        //
                                        // -- apply computed priorities back to field metadata
                                        //
                                        foreach (var entry in priorities) {
                                            if (contentFields.ContainsKey(entry.fieldNameLc)) {
                                                contentFields[entry.fieldNameLc].editSortPriority = entry.priority;
                                            }
                                        }
                                    }
                                    break;
                                }
                            case "sqlindex": {
                                    //
                                    // SQL Indexes
                                    //
                                    string IndexName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "indexname", "");
                                    string TableName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "tableName", "");
                                    string DataSourceName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "DataSourceName", "");
                                    if (string.IsNullOrEmpty(DataSourceName)) {
                                        DataSourceName = "default";
                                    }
                                    bool removeDup = false;
                                    MetadataMiniCollectionModel.MiniCollectionSQLIndexModel dupToRemove = new MetadataMiniCollectionModel.MiniCollectionSQLIndexModel();
                                    foreach (MetadataMiniCollectionModel.MiniCollectionSQLIndexModel index in result.sqlIndexes) {
                                        if (textMatch(index.indexName, IndexName) && textMatch(index.tableName, TableName) && textMatch(index.dataSourceName, DataSourceName)) {
                                            dupToRemove = index;
                                            removeDup = true;
                                            break;
                                        }
                                    }
                                    if (removeDup) {
                                        result.sqlIndexes.Remove(dupToRemove);
                                    }
                                    MetadataMiniCollectionModel.MiniCollectionSQLIndexModel newIndex = new MetadataMiniCollectionModel.MiniCollectionSQLIndexModel {
                                        indexName = IndexName,
                                        tableName = TableName,
                                        dataSourceName = DataSourceName,
                                        fieldNameList = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "FieldNameList", "")
                                    };
                                    result.sqlIndexes.Add(newIndex);
                                    break;
                                }
                            case "adminmenu":
                            case "menuentry":
                            case "navigatorentry": {
                                    //
                                    // Admin Menus / Navigator Entries
                                    string MenuName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "Name", "");
                                    string MenuGuid = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "guid", "");
                                    bool IsNavigator = (NodeName == "navigatorentry");
                                    string MenuKey = null;
                                    if (!IsNavigator) {
                                        MenuKey = toLCase(MenuName);
                                    } else {
                                        MenuKey = MenuGuid;
                                    }
                                    if (!result.menus.ContainsKey(MenuKey)) {
                                        cdefActiveText = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "Active", "1");
                                        if (string.IsNullOrEmpty(cdefActiveText)) {
                                            cdefActiveText = "1";
                                        }
                                        result.menus.Add(MenuKey, new MetadataMiniCollectionModel.MiniCollectionMenuModel {
                                            dataChanged = setAllDataChanged,
                                            name = MenuName,
                                            guid = MenuGuid,
                                            key = MenuKey,
                                            active = GenericController.getBoolean(cdefActiveText),
                                            menuNameSpace = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "NameSpace", ""),
                                            parentName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "ParentName", ""),
                                            contentName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "ContentName", ""),
                                            linkPage = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "LinkPage", ""),
                                            sortOrder = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "SortOrder", ""),
                                            adminOnly = XmlController.getXMLAttributeBoolean(core, metaData_NodeWithinLoop, "AdminOnly", false),
                                            developerOnly = XmlController.getXMLAttributeBoolean(core, metaData_NodeWithinLoop, "DeveloperOnly", false),
                                            newWindow = XmlController.getXMLAttributeBoolean(core, metaData_NodeWithinLoop, "NewWindow", false),
                                            addonName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "AddonName", ""),
                                            addonGuid = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "AddonGuid", ""),
                                            navIconType = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "NavIconType", ""),
                                            navIconTitle = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "NavIconTitle", ""),
                                            isNavigator = IsNavigator
                                        });
                                    }
                                    break;
                                }
                            case "aggregatefunction":
                            case "addon": {
                                    // do nothing
                                    break;
                                }
                            case "style": {
                                    //
                                    // style sheet entries
                                    //
                                    string styleName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "Name", "");
                                    int Ptr = 0;
                                    if (result.styleCnt > 0) {
                                        for (Ptr = 0; Ptr < result.styleCnt; Ptr++) {
                                            if (textMatch(result.styles[Ptr].name, styleName)) {
                                                break;
                                            }
                                        }
                                    }
                                    if (Ptr >= result.styleCnt) {
                                        Ptr = result.styleCnt;
                                        result.styleCnt = result.styleCnt + 1;
                                        Array.Resize(ref result.styles, Ptr);
                                        result.styles[Ptr].name = styleName;
                                    }
                                    var tempVar5 = result.styles[Ptr];
                                    tempVar5.dataChanged = setAllDataChanged;
                                    tempVar5.overwrite = XmlController.getXMLAttributeBoolean(core, metaData_NodeWithinLoop, "Overwrite", false);
                                    tempVar5.copy = metaData_NodeWithinLoop.InnerText;
                                    break;
                                }
                            case "stylesheet": {
                                    //
                                    // style sheet in one entry
                                    //
                                    result.styleSheet = metaData_NodeWithinLoop.InnerText;
                                    break;
                                }
                            case "pagetemplate": {
                                    //
                                    string templateName = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "Name", "");
                                    int Ptr = 0;
                                    if (result.pageTemplateCnt > 0) {
                                        for (Ptr = 0; Ptr < result.pageTemplateCnt; Ptr++) {
                                            if (textMatch(result.pageTemplates[Ptr].name, templateName)) {
                                                break;
                                            }
                                        }
                                    }
                                    if (Ptr >= result.pageTemplateCnt) {
                                        Ptr = result.pageTemplateCnt;
                                        result.pageTemplateCnt = result.pageTemplateCnt + 1;
                                        Array.Resize(ref result.pageTemplates, Ptr);
                                        result.pageTemplates[Ptr].name = templateName;
                                    }
                                    var tempVar6 = result.pageTemplates[Ptr];
                                    tempVar6.copy = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "Copy", "");
                                    tempVar6.guid = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "guid", "");
                                    tempVar6.style = XmlController.getXMLAttribute(core, metaData_NodeWithinLoop, "style", "");
                                    break;
                                }
                            default: {
                                    // do nothing
                                    break;
                                }
                        }
                    }
                    //
                    // Convert Menus.ParentName to Menu.menuNameSpace
                    //
                    foreach (var kvp in result.menus) {
                        MetadataMiniCollectionModel.MiniCollectionMenuModel menu = kvp.Value;
                        if (!string.IsNullOrEmpty(menu.parentName)) {
                            menu.menuNameSpace = GetMenuNameSpace(core, result.menus, menu, "");
                        }
                    }
                }
                return result;
            } catch (Exception ex) {
                string cdefContext = !string.IsNullOrEmpty(result.name) ? $", collection [{result.name}]" : "";
                logger.Error(ex, $"{core.logCommonMessage}{cdefContext}");
                throw;
            }
        }
        //
        //======================================================================================================
        /// <summary>
        /// Verify ccContent and ccFields records from the metadata nodes of a a collection file. This is the last step of loading teh metadata nodes of a collection file. ParentId field is set based on ParentName node.
        /// </summary>
        private static void installMetaDataMiniCollection_BuildDb(CoreController core, bool isBaseCollection, MetadataMiniCollectionModel Collection, bool isNewBuild, bool installDependencies, string logPrefix) {
            try {
                //
                 string logMsgContext = "installing MetaDataMiniCollection BuildDb, collection [" + Collection.name + "]";
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                logger.Info($"{core.logCommonMessage},metadata Load, stage 1: create SQL tables in default datasource");
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                //
                {
                    foreach (KeyValuePair<string, ContentMetadataModel> metaKvp in Collection.metaData) {
                        if (string.IsNullOrWhiteSpace(metaKvp.Value.tableName)) {
                            logger.Warn($"{core.logCommonMessage}, Content [" + metaKvp.Value.name + "] in collection [" + Collection.name + "] cannot be added because the content tablename is empty.");
                            continue;
                        }
                        try {
                            core.db.createSQLTable(metaKvp.Value.tableName);
                        } catch (Exception exTable) {
                            throw new Exception($"Error creating SQL table [{metaKvp.Value.tableName}] for content [{metaKvp.Value.name}] in collection [{Collection.name}]", exTable);
                        }
                        foreach (KeyValuePair<string, ContentFieldMetadataModel> fieldKvp in metaKvp.Value.fields) {
                            if (string.IsNullOrWhiteSpace(fieldKvp.Value.nameLc)) {
                                logger.Warn($"{core.logCommonMessage}, Field [# " + fieldKvp.Value.id + "] in content [" + metaKvp.Value.name + "] in collection [" + Collection.name + "] cannot be added because the field name is empty.");
                                continue;
                            }
                            //
                            // -- if field is deprecated and does not exist, skip SQL column creation entirely
                            if (fieldKvp.Value.deprecated) {
                                int existingFieldId = DbController.getContentFieldId(core, metaKvp.Value.id, fieldKvp.Value.nameLc);
                                if (existingFieldId == 0) {
                                    logger.Info($"{core.logCommonMessage}, Field [{fieldKvp.Value.nameLc}] in content [{metaKvp.Value.name}] is deprecated and does not exist. Skipping installation.");
                                    continue;
                                }
                            }
                            try {
                                core.db.createSQLTableField(metaKvp.Value.tableName, fieldKvp.Value.nameLc, fieldKvp.Value.fieldTypeId, fieldKvp.Value.textLength);
                            } catch (Exception exField) {
                                throw new Exception($"Error creating SQL field [{fieldKvp.Value.nameLc}] (typeId={fieldKvp.Value.fieldTypeId}) in table [{metaKvp.Value.tableName}] for content [{metaKvp.Value.name}] in collection [{Collection.name}]", exField);
                            }
                        }
                    }
                    core.cacheRuntime.clear();
                    core.cache.invalidateAll();
                    PageCacheController.bumpEpoch(core, "collection install metadata");
                }
                //
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                logger.Info($"{core.logCommonMessage},metadata Load, stage 2: if baseCollection, reset isBaseContent and isBaseField");
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                //
                if (isBaseCollection) {
                    core.db.executeNonQuery("update ccfields set isBaseField=0");
                    core.db.executeNonQuery("update ccContent set isBaseContent=0");
                }
                //
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                logger.Info($"{core.logCommonMessage},metadata Load, stage 3: Verify all metadata names in ccContent so GetContentID calls will succeed");
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                //
                // -- handle cdef renames (lookup content by guid and set name)
                foreach ( var keypairvalue in Collection.metaData) {
                    if (!string.IsNullOrEmpty(keypairvalue.Value.guid) && !string.IsNullOrEmpty(keypairvalue.Value.guid)) {
                        core.db.executeNonQuery(@$"
                            update 
                                ccContent 
                            set 
                                name={DbController.encodeSQLText(keypairvalue.Value.name)} 
                            where 
                                ccguid={DbController.encodeSQLText(keypairvalue.Value.guid)}
                        ");
                    }
                }
                //
                List<string> installedContentList = new List<string>();
                using (DataTable rs = core.db.executeQuery("SELECT Name from ccContent")) {
                    if (DbController.isDataTableOk(rs)) {
                        installedContentList = new List<string>(convertDataTableColumntoItemList(rs));
                    }
                }
                //
                foreach (var keypairvalue in Collection.metaData) {
                    if (keypairvalue.Value.dataChanged) {
                        logger.Info($"{core.logCommonMessage},adding metadata name [" + keypairvalue.Value.name + "]");
                        if (!installedContentList.Contains(keypairvalue.Value.name.ToLowerInvariant())) {
                            core.db.executeNonQuery("Insert into ccContent (name,ccguid,active,createkey)values(" + DbController.encodeSQLText(keypairvalue.Value.name) + "," + DbController.encodeSQLText(keypairvalue.Value.guid) + ",1,0);");
                            installedContentList.Add(keypairvalue.Value.name.ToLowerInvariant());
                        }
                    }
                }
                core.cacheRuntime.clear();
                core.cache.invalidateAll();
                PageCacheController.bumpEpoch(core, "collection install metadata");
                //
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                logger.Info($"{core.logCommonMessage},metadata Load, stage 4: Verify content records required for Content Server");
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                //
                BuildController.verifySortMethods(core);
                BuildController.verifyContentFieldTypes(core);
                core.cacheRuntime.clear();
                core.cache.invalidateAll();
                PageCacheController.bumpEpoch(core, "collection install metadata");
                //
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                logger.Info($"{core.logCommonMessage},metadata Load, stage 5: verify 'Content' content definition");
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                //
                // -- pre-load lookup models used by verifyContent_returnId to avoid per-CDef ORM queries
                var tableCache = DbBaseModel.createList<TableModel>(core.cpParent, "(1=1)")
                    .GroupBy(t => (t.name ?? "").ToLowerInvariant())
                    .Where(g => !string.IsNullOrEmpty(g.Key))
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var sortMethodCacheByName = DbBaseModel.createList<SortMethodModelx>(core.cpParent, "(1=1)")
                    .GroupBy(s => (s.name ?? "").ToLowerInvariant())
                    .Where(g => !string.IsNullOrEmpty(g.Key))
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var sortMethodCacheByClause = DbBaseModel.createList<SortMethodModelx>(core.cpParent, "(1=1)")
                    .Where(s => !string.IsNullOrEmpty(s.orderByClause))
                    .GroupBy(s => s.orderByClause.ToLowerInvariant())
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                //
                foreach (var keypairvalue in Collection.metaData) {
                    if (keypairvalue.Value.name.ToLowerInvariant() == "content") {
                        installMetaDataMiniCollection_buildDb_saveMetaDataToDb(core, keypairvalue.Value, logMsgContext, isBaseCollection, false, tableCache, sortMethodCacheByName, sortMethodCacheByClause);
                        break;
                    }
                }
                core.cacheRuntime.clear();
                core.cache.invalidateAll();
                PageCacheController.bumpEpoch(core, "collection install metadata");
                //
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                logger.Info($"{core.logCommonMessage},metadata Load, stage 6: Verify all definitions and fields");
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                //
                foreach (var keypairvalue in Collection.metaData) {
                    ContentMetadataModel workingMetaData = keypairvalue.Value;
                    bool fieldChanged = false;
                    if (!workingMetaData.dataChanged) {
                        foreach (var field in workingMetaData.fields) {
                            fieldChanged = field.Value.dataChanged;
                            if (fieldChanged) { break; }
                        }
                    }
                    if ((fieldChanged || workingMetaData.dataChanged) && (workingMetaData.name.ToLowerInvariant() != "content")) {
                        installMetaDataMiniCollection_buildDb_saveMetaDataToDb(core, workingMetaData, logMsgContext, isBaseCollection, false, tableCache, sortMethodCacheByName, sortMethodCacheByClause);
                    }
                }
                core.cacheRuntime.clear();
                core.cache.invalidateAll();
                PageCacheController.bumpEpoch(core, "collection install metadata");
                //
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                logger.Info($"{core.logCommonMessage},metadata Load, stage 7: Verify all field help");
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                //
                int FieldHelpCId = MetadataController.getRecordIdByUniqueName(core, "content", "Content Field Help");
                foreach (var keypairvalue in Collection.metaData) {
                    ContentMetadataModel workingMetaData = keypairvalue.Value;
                    foreach (var fieldKeyValuePair in workingMetaData.fields) {
                        ContentFieldMetadataModel workingField = fieldKeyValuePair.Value;
                        if (workingField.deprecated) { continue; }
                        if (workingField.helpChanged) {
                            int fieldId = 0;
                            using (var rs = core.db.executeQuery("select f.id from ccfields f left join cccontent c on c.id=f.contentid where (f.name=@fieldName)and(c.name=@contentName) order by f.id", new Dictionary<string, object> { { "@fieldName", workingField.nameLc }, { "@contentName", workingMetaData.name } })) {
                                if (DbController.isDataTableOk(rs)) {
                                    fieldId = GenericController.getInteger(DbController.getDataRowFieldText(rs.Rows[0], "id"));
                                }
                            }
                            if (fieldId == 0) {
                                logger.Warn($"{core.logCommonMessage}, Field help specified for a field that cannot be found, field [{workingField.nameLc}], content [{workingMetaData.name}]");
                            } else {
                                int FieldHelpId = 0;
                                using (var rs = core.db.executeQuery("select id from ccfieldhelp where fieldid=@fieldId order by id", new Dictionary<string, object> { { "@fieldId", fieldId } })) {
                                    if (DbController.isDataTableOk(rs)) {
                                        FieldHelpId = GenericController.getInteger(rs.Rows[0]["id"]);
                                    } else {
                                        FieldHelpId = core.db.insertGetId("ccfieldhelp", 0);
                                    }
                                }
                                if (FieldHelpId != 0) {
                                    string Copy = workingField.helpCustom;
                                    if (string.IsNullOrEmpty(Copy)) { Copy = workingField.helpDefault; }
                                    core.db.executeNonQuery("update ccfieldhelp set active=1,contentcontrolid=@contentControlId,fieldid=@fieldId,helpdefault=@helpDefault where id=@id", new Dictionary<string, object> { { "@contentControlId", FieldHelpCId }, { "@fieldId", fieldId }, { "@helpDefault", Copy }, { "@id", FieldHelpId } });
                                }
                            }
                        }
                    }
                }
                core.cacheRuntime.clear();
                core.cache.invalidateAll();
                PageCacheController.bumpEpoch(core, "collection install metadata");
                //
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                logger.Info($"{core.logCommonMessage},metadata Load, stage 8: create SQL indexes");
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                //
                foreach (MetadataMiniCollectionModel.MiniCollectionSQLIndexModel index in Collection.sqlIndexes) {
                    using (var db = new DbController(core, index.dataSourceName)) {
                        logger.Info($"{core.logCommonMessage},creating index [" + index.indexName + "], fields [" + index.fieldNameList + "], on table [" + index.tableName + "]");
                        db.createSQLIndex(index.tableName, index.indexName, index.fieldNameList);
                    }
                }
                core.cacheRuntime.clear();
                core.cache.invalidateAll();
                PageCacheController.bumpEpoch(core, "collection install metadata");
                //
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                logger.Info($"{core.logCommonMessage},metadata Load, stage 9: Verify All Menu Names, then all Menus");
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                //
                foreach (var kvp in Collection.menus) {
                    var menu = kvp.Value;
                    if (menu.dataChanged) {
                        try {
                            logger.Info($"{core.logCommonMessage},creating navigator entry [" + menu.name + "], namespace [" + menu.menuNameSpace + "], guid [" + menu.guid + "]");
                            BuildController.verifyNavigatorEntry(core, menu, 0);
                        } catch (Exception ex) {
                            logger.Error(ex, $"{core.logCommonMessage}, failed to create navigator entry [{menu.name}], guid [{menu.guid}], namespace [{menu.menuNameSpace}], continuing with remaining entries");
                        }
                    }
                }
                //
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                logger.Info($"{core.logCommonMessage},metadata Load, stage 9: Verify Styles");
                // -------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                //
                if (Collection.styleCnt > 0) {
                    string SiteStyles = core.cdnFiles.readFileText("templates/styles.css");
                    string[] SiteStyleSplit = { };
                    int SiteStyleCnt = 0;
                    if (!string.IsNullOrEmpty(SiteStyles.Trim(' '))) {
                        //
                        // Split with an extra character at the end to guarantee there is an extra split at the end
                        //
                        SiteStyleSplit = (SiteStyles + " ").Split('}');
                        SiteStyleCnt = SiteStyleSplit.GetUpperBound(0) + 1;
                    }
                    var StyleSheetAdd = new StringBuilder();
                    for (var Ptr = 0; Ptr < Collection.styleCnt; Ptr++) {
                        bool Found = false;
                        var tempVar4 = Collection.styles[Ptr];
                        if (tempVar4.dataChanged) {
                            string NewStyleName = tempVar4.name;
                            string NewStyleValue = tempVar4.copy;
                            NewStyleValue = GenericController.strReplace(NewStyleValue, "}", "");
                            NewStyleValue = GenericController.strReplace(NewStyleValue, "{", "");
                            if (SiteStyleCnt > 0) {
                                int SiteStylePtr = 0;
                                for (SiteStylePtr = 0; SiteStylePtr < SiteStyleCnt; SiteStylePtr++) {
                                    string StyleLine = SiteStyleSplit[SiteStylePtr];
                                    int PosNameLineEnd = StyleLine.LastIndexOf("{", StringComparison.InvariantCulture) + 1;
                                    if (PosNameLineEnd > 0) {
                                        int PosNameLineStart = StyleLine.LastIndexOf(Environment.NewLine, PosNameLineEnd - 1, StringComparison.InvariantCulture) + 1;
                                        if (PosNameLineStart > 0) {
                                            //
                                            // Check this site style for a match with the NewStyleName
                                            //
                                            PosNameLineStart = PosNameLineStart + 2;
                                            string TestStyleName = (StyleLine.Substring(PosNameLineStart - 1, PosNameLineEnd - PosNameLineStart)).Trim(' ');
                                            if (GenericController.toLCase(TestStyleName) == GenericController.toLCase(NewStyleName)) {
                                                Found = true;
                                                if (tempVar4.overwrite) {
                                                    //
                                                    // Found - Update style
                                                    //
                                                    SiteStyleSplit[SiteStylePtr] = Environment.NewLine + tempVar4.name + " {" + NewStyleValue;
                                                }
                                                break;
                                            }
                                        }
                                    }
                                }
                            }
                            //
                            // Add or update the stylesheet
                            //
                            if (!Found) {
                                StyleSheetAdd.Append(Environment.NewLine + NewStyleName + " {" + NewStyleValue + "}");
                            }
                        }
                    }
                    SiteStyles = string.Join("}", SiteStyleSplit);
                    if (!StyleSheetAdd.Length.Equals(0)) {
                        SiteStyles = SiteStyles
                            + Environment.NewLine + "\r\n/*"
                            + Environment.NewLine + "Styles added " + core.dateTimeNowMockable + Environment.NewLine + "*/"
                            + Environment.NewLine + StyleSheetAdd;
                    }
                    core.wwwFiles.saveFile("templates/styles.css", SiteStyles, 31536000);
                    //
                    // -- Update stylesheet cache
                    core.siteProperties.setProperty("StylesheetSerialNumber", "-1");
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Update a table from a collection metadata node
        /// </summary>
        internal static void installMetaDataMiniCollection_buildDb_saveMetaDataToDb(
                CoreController core,
                ContentMetadataModel contentMetadata,
                string logMsgContext,
                bool isBaseCollection,
                bool invalidateCache = true,
                Dictionary<string, TableModel> tableCache = null,
                Dictionary<string, SortMethodModelx> sortMethodCacheByName = null,
                Dictionary<string, SortMethodModelx> sortMethodCacheByClause = null) {
            try {
                //
                logMsgContext += ", updating db metadata for content [" + contentMetadata.name + "]";
                logger.Info($"{core.logCommonMessage},{logMsgContext}");
                //
                // -- get contentid and protect content with IsBaseContent true
                {
                    if (contentMetadata.dataChanged) {
                        //
                        // -- update definition
                        ContentMetadataModel.verifyContent_returnId(core, contentMetadata, logMsgContext, invalidateCache, tableCache, sortMethodCacheByName, sortMethodCacheByClause);
                    }
                    //
                    // -- update Content Field Records and Content Field Help records
                    //
                    // -- pre-load all existing field records for this content into a dictionary to avoid per-field SQL queries
                    var existingFieldsByName = new Dictionary<string, ContentFieldModel>(StringComparer.OrdinalIgnoreCase);
                    var allFieldsForContent = DbBaseModel.createList<ContentFieldModel>(core.cpParent, $"(ContentID={DbController.encodeSQLNumber(contentMetadata.id)})");
                    foreach (var field in allFieldsForContent) {
                        if (!string.IsNullOrEmpty(field.name)) {
                            string key = field.name.ToLowerInvariant();
                            if (!existingFieldsByName.ContainsKey(key)) {
                                existingFieldsByName.Add(key, field);
                            }
                        }
                    }
                    //
                    // -- pre-load all help records for fields in this content to avoid per-field SQL queries
                    var fieldIds = allFieldsForContent.Select(f => f.id).Where(fid => fid > 0).ToList();
                    var existingHelpByFieldId = new Dictionary<int, ContentFieldHelpModel>();
                    if (fieldIds.Count > 0) {
                        string fieldIdList = string.Join(",", fieldIds);
                        var allHelpForFields = DbBaseModel.createList<ContentFieldHelpModel>(core.cpParent, $"fieldid in ({fieldIdList})");
                        foreach (var help in allHelpForFields) {
                            if (!existingHelpByFieldId.ContainsKey(help.fieldId)) {
                            existingHelpByFieldId.Add(help.fieldId, help);
                        }
                        }
                    }
                    //
                    // -- shared GUID-to-ID cache for collection and addon lookups across all fields in this CDef
                    var guidToIdCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    //
                    // -- collect field UPDATE SQL for batch execution
                    var batchSqlList = new List<string>();
                    //
                    foreach (var nameValuePair in contentMetadata.fields) {
                        ContentFieldMetadataModel fieldMetadata = nameValuePair.Value;
                        if (fieldMetadata.dataChanged) {
                            //
                            // -- prevent non-base collections from deprecating base fields (the base collection itself can deprecate its own fields)
                            if (fieldMetadata.deprecated && fieldMetadata.isBaseField && !isBaseCollection) {
                                logger.Warn($"{core.logCommonMessage}, Field [{fieldMetadata.nameLc}] in content [{contentMetadata.name}] is marked as deprecated but is a base field. Ignoring deprecated flag.");
                                fieldMetadata.deprecated = false;
                            }
                            //
                            // -- handle deprecated fields: delete existing, skip non-existent
                            if (fieldMetadata.deprecated) {
                                bool fieldExists = existingFieldsByName.ContainsKey(fieldMetadata.nameLc.ToLowerInvariant());
                                if (!fieldExists && fieldMetadata.id > 0) {
                                    //
                                    // -- edge case: field has an ID but wasn't in preloaded dictionary
                                    logger.Warn($"{core.logCommonMessage}, Field [{fieldMetadata.nameLc}] has id={fieldMetadata.id} but not in existingFieldsByName dictionary. Treating as exists.");
                                    fieldExists = true;
                                }
                                if (fieldExists) {
                                    //
                                    // -- field exists: delete the ccFields record and its field help
                                    var existingField = existingFieldsByName[fieldMetadata.nameLc.ToLowerInvariant()];
                                    logger.Info($"{core.logCommonMessage}, Field [{fieldMetadata.nameLc}] in content [{contentMetadata.name}] is deprecated and exists. Deleting ccFields record (id={existingField.id}) and related field help.");
                                    batchSqlList.Add($"DELETE FROM ccFieldHelp WHERE fieldId={existingField.id};");
                                    batchSqlList.Add($"DELETE FROM ccFields WHERE id={existingField.id};");
                                } else {
                                    //
                                    // -- field does not exist: skip installation entirely
                                    logger.Info($"{core.logCommonMessage}, Field [{fieldMetadata.nameLc}] in content [{contentMetadata.name}] is deprecated and does not exist. Skipping ccFields record creation.");
                                }
                                continue;
                            }
                            contentMetadata.verifyContentField(core, fieldMetadata, false, logMsgContext, existingFieldsByName, guidToIdCache, batchSqlList);
                        }
                        //
                        // -- update content field help records
                        if (fieldMetadata.helpChanged) {
                            ContentFieldHelpModel fieldHelp = null;
                            if (fieldMetadata.id > 0 && existingHelpByFieldId.TryGetValue(fieldMetadata.id, out var cachedHelp)) {
                                //
                                // -- found in pre-loaded cache
                                if ((!cachedHelp.helpCustom.Equals(fieldMetadata.helpCustom)) || !cachedHelp.helpDefault.Equals(fieldMetadata.helpDefault)) {
                                    cachedHelp.helpDefault = fieldMetadata.helpDefault;
                                    cachedHelp.helpCustom = fieldMetadata.helpCustom;
                                    cachedHelp.save(core.cpParent);
                                }
                            } else {
                                //
                                // -- not in cache, query individually (new field or field not in original set)
                                var fieldHelpList = DbBaseModel.createList<ContentFieldHelpModel>(core.cpParent, $"fieldid={fieldMetadata.id}");
                                if (fieldHelpList.Count == 0) {
                                    //
                                    // -- no current field help record, if adding help, create record
                                    if ((!string.IsNullOrWhiteSpace(fieldMetadata.helpDefault)) || (!string.IsNullOrWhiteSpace(fieldMetadata.helpCustom))) {
                                        fieldHelp = DbBaseModel.addEmpty<ContentFieldHelpModel>(core.cpParent);
                                        fieldHelp.helpDefault = fieldMetadata.helpDefault;
                                        fieldHelp.helpCustom = fieldMetadata.helpCustom;
                                        fieldHelp.save(core.cpParent);
                                    }
                                } else {
                                    //
                                    // -- if help changed, save it
                                    fieldHelp = fieldHelpList.First();
                                    if ((!fieldHelp.helpCustom.Equals(fieldMetadata.helpCustom)) || !fieldHelp.helpDefault.Equals(fieldMetadata.helpDefault)) {
                                        fieldHelp.helpDefault = fieldMetadata.helpDefault;
                                        fieldHelp.helpCustom = fieldMetadata.helpCustom;
                                        fieldHelp.save(core.cpParent);
                                    }
                                }
                            }
                        }
                    }
                    //
                    // -- flush batched field UPDATE statements in a single connection
                    if (batchSqlList.Count > 0) {
                        using var db = new DbController(core, contentMetadata.dataSourceName);
                        db.executeNonQueryBatch(batchSqlList);
                    }
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        //
        private static string GetMenuNameSpace(CoreController core, Dictionary<string, MetadataMiniCollectionModel.MiniCollectionMenuModel> menus, MetadataMiniCollectionModel.MiniCollectionMenuModel menu, string UsedIDList) {
            string returnAttr = "";
            try {
                string ParentName = null;
                int Ptr = 0;
                string Prefix = null;
                string LCaseParentName = null;

                //
                ParentName = menu.parentName;
                if (!string.IsNullOrEmpty(ParentName)) {
                    LCaseParentName = GenericController.toLCase(ParentName);
                    foreach (var kvp in menus) {
                        MetadataMiniCollectionModel.MiniCollectionMenuModel testMenu = kvp.Value;
                        if (GenericController.strInstr(1, "," + UsedIDList + ",", "," + Ptr + ",") == 0) {
                            if (LCaseParentName == GenericController.toLCase(testMenu.name) && (menu.isNavigator == testMenu.isNavigator)) {
                                Prefix = GetMenuNameSpace(core, menus, testMenu, UsedIDList + "," + menu.guid);
                                if (string.IsNullOrEmpty(Prefix)) {
                                    returnAttr = ParentName;
                                } else {
                                    returnAttr = Prefix + "." + ParentName;
                                }
                                break;
                            }
                        }

                    }
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
            return returnAttr;
        }
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    }
}
