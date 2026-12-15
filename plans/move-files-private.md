# Plan: Private File Storage for Content Fields + New FilePrivate Type

## Context

All file-type fields currently store files on the public CDN filesystem (`core.cdnFiles`). Some field types (FileText, FileHTML, FileHTMLCode) store content that is only read server-side and rendered into pages — these should use private storage. Additionally, there is no field type for uploaded files that should be private (e.g., documents that should not have permanent public URLs). This plan:

1. Routes FileText/FileHTML/FileHTMLCode to private storage (bug fix — `copyRecord` and `deleteFilesFromRow` already partially do this)
2. Adds a new `FilePrivate` field type (25) that uploads to private storage
3. Adds a `GetDownloadUrl()` method to `CPFileSystemBaseClass` so developers can get a time-limited download link from any file system (especially private)
4. Migrates existing FileText/FileHTML/FileHTMLCode files from CDN to private (copy, not move, for downgrade safety)
5. Fixes a bug in `deleteFilesFromRow` where FileCSS/FileJS/FileXML are incorrectly routed to `cdnFiles` instead of matching the fix classification

### File Type Classification (no changes to existing public types)

| Field Type | Storage | Change? |
|---|---|---|
| FileText (10), FileHTML (22), FileHTMLCode (24) | **PRIVATE** | Yes — move from CDN to private |
| **FilePrivate (25)** | **PRIVATE** | **NEW** — uploaded file stored in private |
| File (6), FileImage (11), FileCSS (16), FileXML (17), FileJavaScript (18) | CDN (public) | No change |

---

## Phase 1: Storage Routing Helpers

### 1a. Add `getFieldFileSystem()` to FileController.cs

**File:** [FileController.cs](source/Processor/Controllers/FileController.cs)

Static method returns the correct `FileController` for a given field type:

```csharp
public static FileController getFieldFileSystem(CoreController core, CPContentBaseClass.FieldTypeIdEnum fieldType) {
    switch (fieldType) {
        case CPContentBaseClass.FieldTypeIdEnum.FileText:
        case CPContentBaseClass.FieldTypeIdEnum.FileHTML:
        case CPContentBaseClass.FieldTypeIdEnum.FileHTMLCode:
        case CPContentBaseClass.FieldTypeIdEnum.FilePrivate:
            return core.privateFiles;
        default:
            return core.cdnFiles;
    }
}
```

### 1b. Add `isPrivateFileType()` to FileController.cs

```csharp
public static bool isPrivateFileType(CPContentBaseClass.FieldTypeIdEnum fieldType) {
    switch (fieldType) {
        case CPContentBaseClass.FieldTypeIdEnum.FileText:
        case CPContentBaseClass.FieldTypeIdEnum.FileHTML:
        case CPContentBaseClass.FieldTypeIdEnum.FileHTMLCode:
        case CPContentBaseClass.FieldTypeIdEnum.FilePrivate:
            return true;
        default:
            return false;
    }
}
```

---

## Phase 2: Route FileText/FileHTML/FileHTMLCode to Private Storage

### 2a. Fix `CsModel.getText()` — read from privateFiles with CDN fallback

**File:** [CsModel.cs:1060-1081](source/Processor/Models/Domain/CsModel.cs#L1060-L1081)

Currently line 1080 reads from `core.cdnFiles` for all text-file types. Change to:

```csharp
var fileSystem = FileController.getFieldFileSystem(core, field.fieldTypeId);
string content = fileSystem.readFileText(GenericController.getText(rawData));
if (string.IsNullOrEmpty(content) && fileSystem != core.cdnFiles) {
    // -- migration fallback: file not yet migrated from CDN to private
    content = core.cdnFiles.readFileText(GenericController.getText(rawData));
}
return content;
```

The fallback ensures backward compatibility during migration.

### 2b. Fix `CsModel.set()` — write to privateFiles

**File:** [CsModel.cs:1159-1168](source/Processor/Models/Domain/CsModel.cs#L1159-L1168)

Currently line 1166: `set_saveContentFile(core.cdnFiles, ...)`. Change to:

```csharp
var fileSystem = FileController.getFieldFileSystem(core, field.fieldTypeId);
set_saveContentFile(fileSystem, contentName, field.nameLc, field.fieldTypeId, ref contentToBeSaved, pathFilename_valueInDbField);
```

`set_saveContentFile()` already accepts a `FileController fileSystem` parameter (line 1239).

### 2c. Fix `CsModel.copyRecord()` — consolidate using helper

**File:** [CsModel.cs:161-188](source/Processor/Models/Domain/CsModel.cs#L161-L188)

Currently two separate switch cases: FileCSS/FileXML/FileJS grouped with File/FileImage under cdnFiles (lines 161-174), and FileText/FileHTML/FileHTMLCode under privateFiles (lines 176-188). Consolidate into one case using the helper, also add FilePrivate:

```csharp
case CPContentBaseClass.FieldTypeIdEnum.File:
case CPContentBaseClass.FieldTypeIdEnum.FileImage:
case CPContentBaseClass.FieldTypeIdEnum.FileCSS:
case CPContentBaseClass.FieldTypeIdEnum.FileXML:
case CPContentBaseClass.FieldTypeIdEnum.FileJavaScript:
case CPContentBaseClass.FieldTypeIdEnum.FileText:
case CPContentBaseClass.FieldTypeIdEnum.FileHTML:
case CPContentBaseClass.FieldTypeIdEnum.FileHTMLCode:
case CPContentBaseClass.FieldTypeIdEnum.FilePrivate: {
        string SourceFilename = getFilename(field.nameLc, "", contentMeta.name, field.fieldTypeId);
        if (!string.IsNullOrEmpty(SourceFilename)) {
            string DestFilename = destination.getFilename(field.nameLc, "", destination.contentName, field.fieldTypeId);
            destination.set(field.nameLc, DestFilename);
            var fileSystem = FileController.getFieldFileSystem(core, field.fieldTypeId);
            fileSystem.copyFile(SourceFilename, DestFilename);
        }
        break;
    }
```

### 2d. Fix `MetadataController.deleteFilesFromRow()` — use helper

**File:** [MetadataController.cs:278-295](source/Processor/Controllers/MetadataController.cs#L278-L295)

Replace the switch with the helper. Also add FilePrivate:

```csharp
var fileSystem = FileController.getFieldFileSystem(core, fieldType);
fileSystem.deleteFile(filename);
deleteRecordFolderIfAutoManaged(fileSystem, tableName, fieldName, filename);
```

**Note:** This also fixes the existing bug where FileCSS/FileJS/FileXML are currently grouped with cdnFiles in this method — they should stay on cdnFiles (which is what the helper returns for them), so behavior is preserved for those types. The bug being fixed is that the _existing code at line 288_ routes FileText/FileHTML/FileHTMLCode to `privateFiles` for delete, but the corresponding write path (`set()` at line 1166) writes to `cdnFiles`. After this plan, both read, write, and delete will consistently use privateFiles for these types.

---

## Phase 3: New FilePrivate Field Type

### 3a. Add `FilePrivate = 25` to FieldTypeIdEnum

**File:** [CPContentBaseClass.cs:18-115](source/CPBase/BaseClasses/CPContentBaseClass.cs#L18-L115)

Add after `FileHTMLCode = 24`:

```csharp
/// <summary>
/// Uploaded file stored in private file space (not publicly accessible via CDN).
/// Path is stored in the db as varchar(255). Use cp.PrivateFiles.GetDownloadUrl() to get a time-limited download link.
/// </summary>
FilePrivate = 25
```

### 3b. Add constant to Constants.cs

**File:** [Constants.cs:669](source/Processor/Constants.cs#L669)

Add after `FieldTypeNameLcaseHTMLCodeFile`:

```csharp
internal const string FieldTypeNameLcaseFilePrivate = "fileprivate";
```

### 3c. Add to `getFieldTypeIdFromFieldTypeName()` in DbController.cs

**File:** [DbController.cs:1595-1693](source/Processor/Controllers/DbController.cs#L1595-L1693)

Add before the `default` case:

```csharp
case Constants.FieldTypeNameLcaseFilePrivate:
case "private file": {
        return CPContentBaseClass.FieldTypeIdEnum.FilePrivate;
    }
```

### 3d. Handle FilePrivate in `CsModel.getText()`

**File:** [CsModel.cs:1090-1099](source/Processor/Models/Domain/CsModel.cs#L1090-L1099)

Add `FilePrivate` to the existing File/FileImage case (line 1090) since it returns the filename path like File does:

```csharp
case CPContentBaseClass.FieldTypeIdEnum.File:
case CPContentBaseClass.FieldTypeIdEnum.FileImage:
case CPContentBaseClass.FieldTypeIdEnum.FilePrivate:
case CPContentBaseClass.FieldTypeIdEnum.Link:
// ...
```

### 3e. Handle FilePrivate in `CsModel.set()` for file path storage

**File:** [CsModel.cs:1151-1157](source/Processor/Models/Domain/CsModel.cs#L1151-L1157)

Add `FilePrivate` to the File/FileImage case since it stores a filename path:

```csharp
case CPContentBaseClass.FieldTypeIdEnum.File:
case CPContentBaseClass.FieldTypeIdEnum.FileImage:
case CPContentBaseClass.FieldTypeIdEnum.FilePrivate: {
        SetNeeded = true;
        break;
    }
```

### 3f. Handle FilePrivate in `CsModel.setFormInput()` — upload to privateFiles

**File:** [CsModel.cs:1847-1871](source/Processor/Models/Domain/CsModel.cs#L1847-L1871)

Add `FilePrivate` to the File/FileImage case, but route upload to the correct file system:

```csharp
case CPContentBaseClass.FieldTypeIdEnum.File:
case CPContentBaseClass.FieldTypeIdEnum.FileImage:
case CPContentBaseClass.FieldTypeIdEnum.FilePrivate: {
        // ... existing filename preparation (lines 1851-1862) ...
        var targetFileSystem = FileController.getFieldFileSystem(core, getFieldTypeId(fieldName));
        var WindowsTempFiles = new FileController(core, System.IO.Path.GetTempPath());
        WindowsTempFiles.copyFile(docProperty.windowsTempfilename, dosPathFilename, targetFileSystem);
        targetFileSystem.upload(fieldName, dosPath, ref filename);
        set(fieldName, unixPathFilename);
        return;
    }
```

This routes FilePrivate uploads to `core.privateFiles` while File/FileImage continue to `core.cdnFiles`.

### 3g. Handle FilePrivate in `FileController.getVirtualRecordUnixPathFilename()`

**File:** [FileController.cs:1724-1751](source/Processor/Controllers/FileController.cs#L1724-L1751)

The overload at line 1724 handles content-file types (CSS, XML, JS, etc.) but won't be used for FilePrivate since it behaves like File (uploaded with original filename). No change needed — the overload at line 1711 (which takes `originalFilename`) will be used.

### 3h. Add FilePrivate record to ccfieldtypes via collection XML

**File:** [aoBase51.xml](source/Processor/aoBase51.xml)

Add a `<Data>` record for the new field type in the Content Field Types data section:

```xml
<Data ContentName="Content Field Types">
    <Record Name="FilePrivate" Guid="{GENERATED-GUID}">
    </Record>
</Data>
```

The record ID (25) must match the enum value. This will need to be verified — the collection install may auto-assign IDs. If the data record approach doesn't set the ID correctly, add a migration step in `BuildDataMigrationController` to insert the row with `id=25`.

---

## Phase 4: GetDownloadUrl() on CPFileSystemBaseClass

### 4a. Add abstract method to CPFileSystemBaseClass

**File:** [CPFileSystemBaseClass.cs](source/CPBase/BaseClasses/CPFileSystemBaseClass.cs)

Add a new method (non-breaking — adding new abstract members to CPBase is acceptable since Contensive controls all implementations):

```csharp
/// <summary>
/// Get a time-limited download URL for a file. Copies the file to a temporary
/// CDN location and returns the public URL. The temporary copy is automatically
/// cleaned up by housekeeping after the specified duration.
/// Use this to serve files from PrivateFiles or any file system via a temporary public link.
/// </summary>
/// <param name="pathFilename">The path and filename within this file system</param>
/// <param name="durationMinutes">How long the download link remains valid (default 5 minutes)</param>
/// <returns>A public URL that can be used to download the file</returns>
public abstract string GetDownloadUrl(string pathFilename, int durationMinutes);
/// <summary>
/// Get a time-limited download URL with default 5-minute duration.
/// </summary>
public abstract string GetDownloadUrl(string pathFilename);
```

### 4b. Implement in CPFileSystemClass

**File:** [CPFileSystemClass.cs](source/Processor/Views/CPFileSystemClass.cs)

The implementation needs access to `core` to reach `core.cdnFiles` and `core.appConfig.cdnFileUrl`. Currently `CPFileSystemClass` only holds a `FileController` reference. Add a `CoreController` reference:

```csharp
private CoreController core;

public CPFileSystemClass(CoreController core, FileController fileSystemController) {
    this.core = core;
    this.fileSystemController = fileSystemController;
}
```

Then implement:

```csharp
public override string GetDownloadUrl(string pathFilename, int durationMinutes) {
    return FileDownloadController.getDownloadUrl(core, fileSystemController, pathFilename, durationMinutes);
}

public override string GetDownloadUrl(string pathFilename) {
    return GetDownloadUrl(pathFilename, 5);
}
```

**Note:** Need to check that adding the `core` parameter to the constructor doesn't break existing callers. The existing constructor `CPFileSystemClass(FileController)` must be preserved (or all callers updated).

### 4c. Create FileDownloadController

**New file:** `source/Processor/Controllers/FileDownloadController.cs`

```csharp
public static class FileDownloadController {
    /// <summary>
    /// Copy a file from any file system to a temporary CDN location for download.
    /// Returns the public CDN URL. Temp path: _downloads/{guid}/{filename}
    /// The durationMinutes is stored as metadata for cleanup.
    /// </summary>
    public static string getDownloadUrl(CoreController core, FileController sourceFileSystem, string pathFilename, int durationMinutes) {
        string token = Guid.NewGuid().ToString("N");
        string filename = FileController.getFilename(pathFilename);
        string tempPath = $"_downloads/{token}/{filename}";
        sourceFileSystem.copyFile(pathFilename, tempPath, core.cdnFiles);
        return GenericController.getCdnFileLink(core, tempPath);
    }

    /// <summary>
    /// Delete temporary download files older than maxAgeMinutes.
    /// Called by hourly housekeeping.
    /// </summary>
    public static void cleanupTempDownloads(CoreController core, int maxAgeMinutes = 60) {
        string downloadPath = "_downloads";
        if (!core.cdnFiles.pathExists(downloadPath)) { return; }
        foreach (var folder in core.cdnFiles.getFolderList(downloadPath)) {
            var files = core.cdnFiles.getFileList($"{downloadPath}/{folder.Name}");
            bool allExpired = true;
            foreach (var file in files) {
                if (file.DateLastModified.HasValue && file.DateLastModified.Value.AddMinutes(maxAgeMinutes) > core.dateTimeNowMockable) {
                    allExpired = false;
                    break;
                }
            }
            if (allExpired && files.Count > 0) {
                core.cdnFiles.deleteFolder($"{downloadPath}/{folder.Name}");
            }
        }
    }
}
```

### 4d. Add cleanup to hourly housekeeping

**File:** [HousekeepHourlyTasksClass.cs:35](source/Processor/Addons/Housekeeping/HousekeepHourlyTasksClass.cs#L35)

Add after the existing temp file cleanup:

```csharp
// -- cleanup temporary download files
FileDownloadController.cleanupTempDownloads(env.core);
```

### 4e. Update callers that instantiate CPFileSystemClass

Need to find all places `new CPFileSystemClass(...)` is called and pass `core` as well. Search for these and update.

---

## Phase 5: Data Migration (copy CDN to private for FileText/FileHTML/FileHTMLCode)

### 5a. Add migration step to BuildDataMigrationController

**File:** [BuildDataMigrationController.cs](source/Processor/Controllers/Build/BuildDataMigrationController.cs)

Add a new method called from `migrateData()`:

```csharp
private static void migrateTextFileFieldsToPrivate(CoreController core, string logPrefix) {
    string migrationKey = "textFileFieldsMigratedToPrivate";
    if (core.siteProperties.getBoolean(migrationKey, false)) { return; }

    logger.Info($"{logPrefix}, migrateTextFileFieldsToPrivate, start");

    // -- find all content definitions with FileText/FileHTML/FileHTMLCode fields
    foreach (var contentMeta in ContentMetadataModel.createList(core)) {
        foreach (var kvp in contentMeta.fields) {
            var field = kvp.Value;
            if (field.fieldTypeId != CPContentBaseClass.FieldTypeIdEnum.FileText
                && field.fieldTypeId != CPContentBaseClass.FieldTypeIdEnum.FileHTML
                && field.fieldTypeId != CPContentBaseClass.FieldTypeIdEnum.FileHTMLCode) {
                continue;
            }
            // -- query records with non-empty file paths
            string sql = $"select id, [{field.nameLc}] from [{contentMeta.tableName}] where [{field.nameLc}] is not null and [{field.nameLc}] <> ''";
            using var dt = core.db.executeQuery(sql);
            if (dt?.Rows == null) { continue; }
            foreach (DataRow row in dt.Rows) {
                string pathFilename = row[field.nameLc]?.ToString() ?? "";
                if (string.IsNullOrEmpty(pathFilename)) { continue; }
                // -- copy from CDN to private (skip if already exists)
                if (!core.privateFiles.fileExists(pathFilename) && core.cdnFiles.fileExists(pathFilename)) {
                    core.cdnFiles.copyFile(pathFilename, pathFilename, core.privateFiles);
                }
            }
        }
    }

    core.siteProperties.setProperty(migrationKey, "true");
    logger.Info($"{logPrefix}, migrateTextFileFieldsToPrivate, complete");
}
```

**Key:** Files are **copied, not moved**. CDN copies remain for downgrade safety.

### 5b. Add opt-in cleanup for CDN copies (run later)

**New file:** `source/Processor/Addons/Housekeeping/FileStorageCleanupClass.cs`

A housekeeping class that:
1. Only runs if site property `textFileFieldsCdnCleanupEnabled = true` (admin opt-in)
2. Only runs if `textFileFieldsMigratedToPrivate = true`
3. For each FileText/FileHTML/FileHTMLCode field, verifies file exists in private, then deletes the CDN copy

---

## Files to Modify

| File | Changes |
|---|---|
| [CPContentBaseClass.cs](source/CPBase/BaseClasses/CPContentBaseClass.cs) | Add `FilePrivate = 25` to FieldTypeIdEnum |
| [CPFileSystemBaseClass.cs](source/CPBase/BaseClasses/CPFileSystemBaseClass.cs) | Add `GetDownloadUrl()` abstract methods |
| [CPFileSystemClass.cs](source/Processor/Views/CPFileSystemClass.cs) | Implement `GetDownloadUrl()`, add `core` reference |
| [FileController.cs](source/Processor/Controllers/FileController.cs) | Add `getFieldFileSystem()`, `isPrivateFileType()` |
| [CsModel.cs](source/Processor/Models/Domain/CsModel.cs) | Fix `getText()` (L1080), `set()` (L1166), `setFormInput()` (L1864), `copyRecord()` (L161-188); add FilePrivate to relevant cases |
| [MetadataController.cs](source/Processor/Controllers/MetadataController.cs) | Fix `deleteFilesFromRow()` (L278-295) to use helper |
| [Constants.cs](source/Processor/Constants.cs) | Add `FieldTypeNameLcaseFilePrivate` |
| [DbController.cs](source/Processor/Controllers/DbController.cs) | Add FilePrivate case to `getFieldTypeIdFromFieldTypeName()` |
| [HousekeepHourlyTasksClass.cs](source/Processor/Addons/Housekeeping/HousekeepHourlyTasksClass.cs) | Add temp download cleanup |
| [BuildDataMigrationController.cs](source/Processor/Controllers/Build/BuildDataMigrationController.cs) | Add CDN → private copy migration |
| [aoBase51.xml](source/Processor/aoBase51.xml) | Add FilePrivate data record to ccfieldtypes |

## New Files to Create

| File | Purpose |
|---|---|
| `source/Processor/Controllers/FileDownloadController.cs` | On-demand file → temp CDN copy + cleanup for `GetDownloadUrl()` |
| `source/Processor/Addons/Housekeeping/FileStorageCleanupClass.cs` | Opt-in cleanup of CDN copies after migration |

## Verification

1. **Build**: `dotnet build` on the solution — no compile errors
2. **Text file fields**: Create a record with FileText field, save content, verify file written to privateFiles, verify `getText()` returns content (should read from private, with CDN fallback)
3. **FilePrivate upload**: Create a content definition with a FilePrivate field, upload a file, verify it goes to privateFiles (not CDN)
4. **GetDownloadUrl**: Call `cp.PrivateFiles.GetDownloadUrl("somepath/file.pdf")`, verify it copies to `_downloads/{guid}/file.pdf` on CDN and returns a valid URL
5. **Housekeeping cleanup**: Verify `_downloads/` temp files are cleaned up after expiry
6. **Migration**: Run the migration step, verify files copied from CDN to private for FileText/FileHTML/FileHTMLCode fields
7. **Downgrade safety**: After migration, verify CDN copies still exist
8. **Run existing tests**: `dotnet test` on ProcessorTests and ModelsTests
