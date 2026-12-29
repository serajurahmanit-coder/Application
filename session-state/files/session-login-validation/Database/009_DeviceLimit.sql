-- Apply after 008_ActivityConnectionMetadata.sql. Idempotent; existing users get the default limit of 1 active session.
-- Only the User role is limited. A subscription plan can later set MaxActiveSessions per user.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH(N'dbo.Users', N'MaxActiveSessions') IS NULL
	ALTER TABLE dbo.Users ADD MaxActiveSessions int NOT NULL
		CONSTRAINT DF_Users_MaxActiveSessions DEFAULT 1
		CONSTRAINT CK_Users_MaxActiveSessions CHECK (MaxActiveSessions >= 1);
COMMIT TRANSACTION;
