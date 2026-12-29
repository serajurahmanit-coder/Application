-- Apply after 001_CreateIdentitySchema.sql. Existing sessions cannot be refreshed;
-- users with those sessions must sign in again because their access expiry is unknown.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.RefreshSessions', N'AccessTokenExpiresAt') IS NULL
BEGIN
	ALTER TABLE dbo.RefreshSessions ADD AccessTokenExpiresAt datetimeoffset(7) NULL;
END;

COMMIT TRANSACTION;
