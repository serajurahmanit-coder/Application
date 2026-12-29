-- Requires Identity 001-009 and 011, and Core billing 010. Apply explicitly after backup.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.Customers', N'U') IS NULL
BEGIN
 CREATE TABLE dbo.Customers (
  Id uniqueidentifier NOT NULL CONSTRAINT PK_Customers PRIMARY KEY,
  UserId uniqueidentifier NOT NULL CONSTRAINT FK_Customers_Users REFERENCES dbo.Users(Id),
  Name nvarchar(150) NOT NULL, Contact nvarchar(200) NOT NULL,
  CONSTRAINT UX_Customers_UserId UNIQUE(UserId));
END;
IF OBJECT_ID(N'dbo.Tickets', N'U') IS NULL
BEGIN
 CREATE TABLE dbo.Tickets (
  Id uniqueidentifier NOT NULL CONSTRAINT PK_Tickets PRIMARY KEY,
  CustomerId uniqueidentifier NOT NULL CONSTRAINT FK_Tickets_Customers REFERENCES dbo.Customers(Id),
  Subject nvarchar(200) NOT NULL, Description nvarchar(4000) NOT NULL,
  Status nvarchar(20) NOT NULL CONSTRAINT CK_Tickets_Status CHECK(Status IN ('Open','InProgress','Resolved')),
  Resolution nvarchar(4000) NULL, CreatedAt datetimeoffset(7) NOT NULL,
  CONSTRAINT CK_Tickets_Resolution CHECK((Status IN ('Open','InProgress') AND Resolution IS NULL) OR (Status='Resolved' AND Resolution IS NOT NULL AND LEN(LTRIM(RTRIM(Resolution)))>0)));
 CREATE INDEX IX_Tickets_CustomerId ON dbo.Tickets(CustomerId,CreatedAt);
END;
IF OBJECT_ID(N'billing.Payments', N'U') IS NULL
BEGIN
 CREATE TABLE billing.Payments (
  Id uniqueidentifier NOT NULL CONSTRAINT PK_BillingPayments PRIMARY KEY,
  UserId uniqueidentifier NOT NULL CONSTRAINT FK_BillingPayments_Users REFERENCES dbo.Users(Id),
  QuoteId uniqueidentifier NOT NULL CONSTRAINT FK_BillingPayments_Quotes REFERENCES billing.Quotes(Id),
  OrderId nvarchar(100) NOT NULL CONSTRAINT UX_BillingPayments_Order UNIQUE,
  PaymentId nvarchar(100) NULL, Amount decimal(19,2) NOT NULL CHECK(Amount>0), Currency char(3) NOT NULL CHECK(Currency='INR'),
  Status nvarchar(20) NOT NULL CHECK(Status IN ('Created','Captured','Reconcile')), CreatedAt datetimeoffset(7) NOT NULL);
 CREATE UNIQUE INDEX UX_BillingPayments_PaymentId ON billing.Payments(PaymentId) WHERE PaymentId IS NOT NULL;
 CREATE UNIQUE INDEX UX_BillingPayments_Quote ON billing.Payments(QuoteId);
END;
COMMIT TRANSACTION;
