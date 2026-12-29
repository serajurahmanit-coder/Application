-- Apply after 010_Billing.sql. Existing Admin users are upgraded only on the first application.
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.IdentityRoleMigrations', N'U') IS NULL
	CREATE TABLE dbo.IdentityRoleMigrations (Version int NOT NULL PRIMARY KEY, AppliedAt datetimeoffset(7) NOT NULL);

INSERT dbo.Roles (Name)
SELECT Name FROM (VALUES (N'Super Admin'), (N'Admin'), (N'Manager'), (N'Support'), (N'Accountant'), (N'User')) roles(Name)
WHERE NOT EXISTS (SELECT 1 FROM dbo.Roles existing WHERE existing.Name = roles.Name);

IF OBJECT_ID(N'dbo.Permissions', N'U') IS NULL
	CREATE TABLE dbo.Permissions (
		Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Permissions PRIMARY KEY,
		Code nvarchar(50) NOT NULL CONSTRAINT UQ_Permissions_Code UNIQUE,
		Description nvarchar(100) NOT NULL
	);
IF OBJECT_ID(N'dbo.RolePermissions', N'U') IS NULL
	CREATE TABLE dbo.RolePermissions (
		RoleId int NOT NULL REFERENCES dbo.Roles(Id),
		PermissionId int NOT NULL REFERENCES dbo.Permissions(Id),
		CONSTRAINT PK_RolePermissions PRIMARY KEY (RoleId, PermissionId)
	);

DECLARE @Mapping TABLE (RoleName nvarchar(50), Code nvarchar(50), Description nvarchar(100));
INSERT @Mapping VALUES
	(N'Super Admin', N'FullAccess', N'Full access'),
	(N'Admin', N'ManageUsers', N'Manage users'),
	(N'Manager', N'ManageCustomers', N'Manage customers'),
	(N'Support', N'HandleTickets', N'Handle tickets'),
	(N'Accountant', N'PaymentsReports', N'Payments & Reports'),
	(N'User', N'GeneralUser', N'General user');
INSERT dbo.Permissions (Code, Description)
SELECT Code, Description FROM @Mapping m WHERE NOT EXISTS (SELECT 1 FROM dbo.Permissions p WHERE p.Code = m.Code);
INSERT dbo.RolePermissions (RoleId, PermissionId)
SELECT r.Id, p.Id FROM @Mapping m JOIN dbo.Roles r ON r.Name = m.RoleName JOIN dbo.Permissions p ON p.Code = m.Code
WHERE NOT EXISTS (SELECT 1 FROM dbo.RolePermissions rp WHERE rp.RoleId = r.Id AND rp.PermissionId = p.Id);

IF NOT EXISTS (SELECT 1 FROM dbo.IdentityRoleMigrations WITH (UPDLOCK, HOLDLOCK) WHERE Version = 11)
BEGIN
	DECLARE @Upgraded TABLE (UserId uniqueidentifier PRIMARY KEY);
	DECLARE @Now datetimeoffset(7) = SYSDATETIMEOFFSET();
	UPDATE ur SET RoleId = (SELECT Id FROM dbo.Roles WHERE Name = N'Super Admin')
	OUTPUT inserted.UserId INTO @Upgraded
	FROM dbo.UserRoles ur JOIN dbo.Roles r ON r.Id = ur.RoleId WHERE r.Name = N'Admin';
	UPDATE u SET TokenVersion = TokenVersion + 1, UpdatedAt = @Now FROM dbo.Users u JOIN @Upgraded x ON x.UserId = u.Id;
	UPDATE s SET RevokedAt = @Now FROM dbo.RefreshSessions s JOIN @Upgraded x ON x.UserId = s.UserId WHERE s.RevokedAt IS NULL;
	INSERT dbo.IdentityRoleMigrations VALUES (11, @Now);
END;

COMMIT TRANSACTION;
