-- Apply after 007_UserNames.sql; existing audit rows remain unchanged.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH(N'dbo.AdminActivity', N'DeviceType') IS NULL
    ALTER TABLE dbo.AdminActivity ADD DeviceType nvarchar(20) NULL;
IF COL_LENGTH(N'dbo.AdminActivity', N'Browser') IS NULL
    ALTER TABLE dbo.AdminActivity ADD Browser nvarchar(50) NULL;
IF COL_LENGTH(N'dbo.AdminActivity', N'OperatingSystem') IS NULL
    ALTER TABLE dbo.AdminActivity ADD OperatingSystem nvarchar(50) NULL;
IF COL_LENGTH(N'dbo.AdminActivity', N'IpAddress') IS NULL
    ALTER TABLE dbo.AdminActivity ADD IpAddress nvarchar(45) NULL;
IF COL_LENGTH(N'dbo.AdminActivity', N'ApplicationHost') IS NULL
    ALTER TABLE dbo.AdminActivity ADD ApplicationHost nvarchar(253) NULL;
IF COL_LENGTH(N'dbo.AdminActivity', N'Location') IS NULL
    ALTER TABLE dbo.AdminActivity ADD Location nvarchar(20) NULL;
IF COL_LENGTH(N'dbo.AdminActivity', N'SessionId') IS NULL
    ALTER TABLE dbo.AdminActivity ADD SessionId uniqueidentifier NULL;
IF COL_LENGTH(N'dbo.AdminActivity', N'Outcome') IS NULL
    ALTER TABLE dbo.AdminActivity ADD Outcome nvarchar(20) NULL;
IF COL_LENGTH(N'dbo.AdminActivity', N'Reason') IS NULL
    ALTER TABLE dbo.AdminActivity ADD Reason nvarchar(50) NULL;
IF COL_LENGTH(N'dbo.AdminActivity', N'CorrelationId') IS NULL
    ALTER TABLE dbo.AdminActivity ADD CorrelationId nvarchar(100) NULL;
COMMIT TRANSACTION;
