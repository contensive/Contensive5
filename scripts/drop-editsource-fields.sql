-- drop-editsource-fields.sql
-- Drops the legacy EditArchive, EditBlank, and EditSourceID columns from all tables.
-- Handles dependent indexes and default constraints automatically.

DECLARE @sql NVARCHAR(MAX) = '';

-- drop indexes that depend on these columns
SELECT @sql = @sql +
    'DROP INDEX ' + QUOTENAME(i.name) + ' ON ' + QUOTENAME(s.name) + '.' + QUOTENAME(t.name) + ';' + CHAR(13)
FROM sys.index_columns ic
JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
JOIN sys.tables t ON t.object_id = ic.object_id
JOIN sys.schemas s ON s.schema_id = t.schema_id
WHERE c.name IN ('editsourceid', 'editarchive', 'editblank')
    AND i.is_primary_key = 0;

-- drop default constraints on these columns
SELECT @sql = @sql +
    'ALTER TABLE ' + QUOTENAME(s.name) + '.' + QUOTENAME(t.name) +
    ' DROP CONSTRAINT ' + QUOTENAME(dc.name) + ';' + CHAR(13)
FROM sys.default_constraints dc
JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
JOIN sys.tables t ON t.object_id = dc.parent_object_id
JOIN sys.schemas s ON s.schema_id = t.schema_id
WHERE c.name IN ('editsourceid', 'editarchive', 'editblank');

-- drop the columns
SELECT @sql = @sql +
    'ALTER TABLE ' + QUOTENAME(t.TABLE_SCHEMA) + '.' + QUOTENAME(t.TABLE_NAME) +
    ' DROP COLUMN ' + QUOTENAME(c.COLUMN_NAME) + ';' + CHAR(13)
FROM INFORMATION_SCHEMA.COLUMNS c
JOIN INFORMATION_SCHEMA.TABLES t
    ON t.TABLE_NAME = c.TABLE_NAME
    AND t.TABLE_SCHEMA = c.TABLE_SCHEMA
WHERE c.COLUMN_NAME IN ('editsourceid', 'editarchive', 'editblank')
    AND t.TABLE_TYPE = 'BASE TABLE'
ORDER BY t.TABLE_NAME, c.COLUMN_NAME;

EXEC sp_executesql @sql;
