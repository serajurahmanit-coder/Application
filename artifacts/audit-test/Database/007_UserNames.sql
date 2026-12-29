-- Apply after 006_UserManagement.sql; existing login IDs and names are left untouched.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH(N'dbo.Users', N'FirstName') IS NULL
    ALTER TABLE dbo.Users ADD FirstName nvarchar(100) NULL;
IF COL_LENGTH(N'dbo.Users', N'MiddleName') IS NULL
    ALTER TABLE dbo.Users ADD MiddleName nvarchar(100) NULL;
IF COL_LENGTH(N'dbo.Users', N'LastName') IS NULL
    ALTER TABLE dbo.Users ADD LastName nvarchar(100) NULL;
COMMIT TRANSACTION;
