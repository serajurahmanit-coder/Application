-- Apply after 003_EmailVerification.sql. Existing email/legacy accounts are unchanged.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.Users', N'IsDevelopmentMobileAccount') IS NULL
	ALTER TABLE dbo.Users ADD IsDevelopmentMobileAccount bit NOT NULL
		CONSTRAINT DF_Users_IsDevelopmentMobileAccount DEFAULT 0;
IF COL_LENGTH(N'dbo.Users', N'MobileConfirmedAt') IS NULL
	ALTER TABLE dbo.Users ADD MobileConfirmedAt datetimeoffset(7) NULL;

IF OBJECT_ID(N'dbo.MobileVerificationCodes', N'U') IS NULL
BEGIN
	CREATE TABLE dbo.MobileVerificationCodes
	(
		UserId uniqueidentifier NOT NULL CONSTRAINT PK_MobileVerificationCodes PRIMARY KEY,
		CodeHash char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
		ExpiresAt datetimeoffset(7) NOT NULL,
		SentAt datetimeoffset(7) NOT NULL,
		FailedAttempts int NOT NULL CONSTRAINT DF_MobileVerificationCodes_FailedAttempts DEFAULT 0,
		CONSTRAINT FK_MobileVerificationCodes_Users FOREIGN KEY (UserId)
			REFERENCES dbo.Users(Id) ON DELETE CASCADE,
		CONSTRAINT CK_MobileVerificationCodes_FailedAttempts CHECK (FailedAttempts >= 0)
	);
END;

COMMIT TRANSACTION;
