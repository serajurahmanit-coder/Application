-- Apply after 002_RefreshAfterAccessExpiry.sql.
-- Adds email and mobile number to users, plus one-time email verification codes.
-- Existing accounts keep NULL email/mobile values and continue signing in with their user ID.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.Users', N'Email') IS NULL
	ALTER TABLE dbo.Users ADD Email nvarchar(256) NULL;
IF COL_LENGTH(N'dbo.Users', N'NormalizedEmail') IS NULL
	ALTER TABLE dbo.Users ADD NormalizedEmail nvarchar(256) COLLATE Latin1_General_100_BIN2 NULL;
IF COL_LENGTH(N'dbo.Users', N'MobileNumber') IS NULL
	ALTER TABLE dbo.Users ADD MobileNumber nvarchar(16) NULL;
IF COL_LENGTH(N'dbo.Users', N'EmailConfirmedAt') IS NULL
	ALTER TABLE dbo.Users ADD EmailConfirmedAt datetimeoffset(7) NULL;

-- Dynamic SQL: the new columns do not exist when this batch is compiled.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Users_NormalizedEmail' AND object_id = OBJECT_ID(N'dbo.Users'))
	EXEC (N'CREATE UNIQUE INDEX UX_Users_NormalizedEmail ON dbo.Users(NormalizedEmail) WHERE NormalizedEmail IS NOT NULL;');
IF OBJECT_ID(N'dbo.CK_Users_EmailNormalized', N'C') IS NULL
	EXEC (N'ALTER TABLE dbo.Users ADD CONSTRAINT CK_Users_EmailNormalized
		CHECK ((Email IS NULL AND NormalizedEmail IS NULL) OR (Email IS NOT NULL AND NormalizedEmail IS NOT NULL));');

IF OBJECT_ID(N'dbo.EmailVerificationCodes', N'U') IS NULL
BEGIN
	CREATE TABLE dbo.EmailVerificationCodes
	(
		UserId uniqueidentifier NOT NULL CONSTRAINT PK_EmailVerificationCodes PRIMARY KEY,
		CodeHash char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
		ExpiresAt datetimeoffset(7) NOT NULL,
		SentAt datetimeoffset(7) NOT NULL,
		FailedAttempts int NOT NULL CONSTRAINT DF_EmailVerificationCodes_FailedAttempts DEFAULT 0,
		CONSTRAINT FK_EmailVerificationCodes_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(Id) ON DELETE CASCADE,
		CONSTRAINT CK_EmailVerificationCodes_FailedAttempts CHECK (FailedAttempts >= 0)
	);
END;

COMMIT TRANSACTION;
