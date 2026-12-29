-- Apply after 005_AdminActivity.sql. One user has one role; roles are shared by many users.
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.Users', N'CreatedAt') IS NULL
	ALTER TABLE dbo.Users ADD CreatedAt datetimeoffset(7) NULL;
IF COL_LENGTH(N'dbo.Users', N'UpdatedAt') IS NULL
	ALTER TABLE dbo.Users ADD UpdatedAt datetimeoffset(7) NULL;
IF COL_LENGTH(N'dbo.Users', N'PasswordChangedAt') IS NULL
	ALTER TABLE dbo.Users ADD PasswordChangedAt datetimeoffset(7) NULL;
IF COL_LENGTH(N'dbo.Users', N'TokenVersion') IS NULL
	ALTER TABLE dbo.Users ADD TokenVersion int NOT NULL CONSTRAINT DF_Users_TokenVersion DEFAULT 0;
IF COL_LENGTH(N'dbo.Users', N'IsManagedAccount') IS NULL
	ALTER TABLE dbo.Users ADD IsManagedAccount bit NOT NULL CONSTRAINT DF_Users_IsManagedAccount DEFAULT 0;
IF COL_LENGTH(N'dbo.AdminActivity', N'TargetUserId') IS NULL
	ALTER TABLE dbo.AdminActivity ADD TargetUserId uniqueidentifier NULL;
IF COL_LENGTH(N'dbo.AdminActivity', N'Details') IS NULL
	ALTER TABLE dbo.AdminActivity ADD Details nvarchar(1000) NULL;

-- Preserve Admin when consolidating old dual-role assignments; otherwise retain User.
IF EXISTS (SELECT 1 FROM dbo.UserRoles ur JOIN dbo.Roles r ON r.Id = ur.RoleId WHERE r.Name NOT IN (N'Admin', N'User'))
	THROW 50002, 'Unexpected roles exist. Review assignments before migrating.', 1;
;WITH ranked AS
(
	SELECT ur.UserId, ur.RoleId, ROW_NUMBER() OVER
		(PARTITION BY ur.UserId ORDER BY CASE WHEN r.Name = N'Admin' THEN 0 ELSE 1 END, r.Id) AS rn
	FROM dbo.UserRoles ur JOIN dbo.Roles r ON r.Id = ur.RoleId
)
DELETE ur FROM dbo.UserRoles ur JOIN ranked x ON x.UserId = ur.UserId AND x.RoleId = ur.RoleId WHERE x.rn > 1;
INSERT dbo.UserRoles (UserId, RoleId)
	SELECT u.Id, r.Id FROM dbo.Users u CROSS JOIN dbo.Roles r
	WHERE r.Name = N'User' AND NOT EXISTS (SELECT 1 FROM dbo.UserRoles ur WHERE ur.UserId = u.Id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.UserRoles') AND name = N'UX_UserRoles_OneRolePerUser')
	CREATE UNIQUE INDEX UX_UserRoles_OneRolePerUser ON dbo.UserRoles(UserId);

COMMIT TRANSACTION;
