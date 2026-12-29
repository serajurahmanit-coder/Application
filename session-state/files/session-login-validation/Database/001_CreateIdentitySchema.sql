SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.Users', N'U') IS NULL
BEGIN
	CREATE TABLE dbo.Users
	(
		Id uniqueidentifier NOT NULL CONSTRAINT PK_Users PRIMARY KEY,
		UserId nvarchar(100) NOT NULL,
		NormalizedUserId nvarchar(100) COLLATE Latin1_General_100_BIN2 NOT NULL,
		PasswordHash nvarchar(512) NOT NULL,
		IsActive bit NOT NULL CONSTRAINT DF_Users_IsActive DEFAULT 1,
		FailedLoginCount int NOT NULL CONSTRAINT DF_Users_FailedLoginCount DEFAULT 0,
		LockoutEnd datetimeoffset(7) NULL,
		CONSTRAINT UQ_Users_NormalizedUserId UNIQUE (NormalizedUserId),
		CONSTRAINT CK_Users_FailedLoginCount CHECK (FailedLoginCount >= 0)
	);
END;

IF OBJECT_ID(N'dbo.Roles', N'U') IS NULL
BEGIN
	CREATE TABLE dbo.Roles
	(
		Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Roles PRIMARY KEY,
		Name nvarchar(50) NOT NULL CONSTRAINT UQ_Roles_Name UNIQUE
	);
END;

IF OBJECT_ID(N'dbo.UserRoles', N'U') IS NULL
BEGIN
	CREATE TABLE dbo.UserRoles
	(
		UserId uniqueidentifier NOT NULL,
		RoleId int NOT NULL,
		CONSTRAINT PK_UserRoles PRIMARY KEY (UserId, RoleId),
		CONSTRAINT FK_UserRoles_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(Id) ON DELETE CASCADE,
		CONSTRAINT FK_UserRoles_Roles FOREIGN KEY (RoleId) REFERENCES dbo.Roles(Id) ON DELETE CASCADE
	);
	CREATE INDEX IX_UserRoles_RoleId ON dbo.UserRoles(RoleId);
END;

IF NOT EXISTS (SELECT 1 FROM dbo.Roles WHERE Name = N'Admin')
	INSERT dbo.Roles (Name) VALUES (N'Admin');
IF NOT EXISTS (SELECT 1 FROM dbo.Roles WHERE Name = N'User')
	INSERT dbo.Roles (Name) VALUES (N'User');

INSERT dbo.UserRoles (UserId, RoleId)
SELECT u.Id, r.Id
FROM dbo.Users AS u
CROSS JOIN dbo.Roles AS r
WHERE r.Name = N'User'
  AND NOT EXISTS (SELECT 1 FROM dbo.UserRoles AS ur WHERE ur.UserId = u.Id);

IF OBJECT_ID(N'dbo.RefreshSessions', N'U') IS NULL
BEGIN
	CREATE TABLE dbo.RefreshSessions
	(
		Id uniqueidentifier NOT NULL CONSTRAINT PK_RefreshSessions PRIMARY KEY,
		UserId uniqueidentifier NOT NULL,
		ExpiresAt datetimeoffset(7) NOT NULL,
		RevokedAt datetimeoffset(7) NULL,
		CONSTRAINT FK_RefreshSessions_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(Id)
	);
	CREATE INDEX IX_RefreshSessions_UserId ON dbo.RefreshSessions(UserId);
	CREATE INDEX IX_RefreshSessions_ExpiresAt ON dbo.RefreshSessions(ExpiresAt);
END;

IF OBJECT_ID(N'dbo.RefreshTokens', N'U') IS NULL
BEGIN
	CREATE TABLE dbo.RefreshTokens
	(
		TokenHash char(64) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT PK_RefreshTokens PRIMARY KEY,
		SessionId uniqueidentifier NOT NULL,
		ConsumedAt datetimeoffset(7) NULL,
		CONSTRAINT FK_RefreshTokens_Sessions FOREIGN KEY (SessionId) REFERENCES dbo.RefreshSessions(Id) ON DELETE CASCADE
	);
	CREATE INDEX IX_RefreshTokens_SessionId ON dbo.RefreshTokens(SessionId);
END;

COMMIT TRANSACTION;
