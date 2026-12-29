-- Apply after 004_DevelopmentMobileOtp.sql. Activity is recorded from this migration onward.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.AdminActivity', N'U') IS NULL
BEGIN
	CREATE TABLE dbo.AdminActivity
	(
		Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_AdminActivity PRIMARY KEY,
		ActorId uniqueidentifier NOT NULL,
		Action nvarchar(50) NOT NULL,
		Method varchar(10) NULL,
		Endpoint nvarchar(200) NULL,
		StatusCode int NOT NULL,
		OccurredAt datetimeoffset(7) NOT NULL,
		CONSTRAINT CK_AdminActivity_StatusCode CHECK (StatusCode BETWEEN 100 AND 599)
	);
	CREATE INDEX IX_AdminActivity_OccurredAt ON dbo.AdminActivity(OccurredAt DESC, Id DESC);
	CREATE INDEX IX_AdminActivity_ActorId ON dbo.AdminActivity(ActorId, Id DESC);
END;

COMMIT TRANSACTION;
