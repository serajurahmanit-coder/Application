-- Requires 001-009. No payment/provider activation is implemented by this migration.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF SCHEMA_ID(N'billing') IS NULL EXEC(N'CREATE SCHEMA billing');
IF OBJECT_ID(N'billing.Plans') IS NULL
BEGIN
 CREATE TABLE billing.Plans (
  Id uniqueidentifier NOT NULL PRIMARY KEY, Code nvarchar(50) NOT NULL UNIQUE,
  IsFree bit NOT NULL DEFAULT 0, IsActive bit NOT NULL DEFAULT 1,
  Revision int NOT NULL DEFAULT 1 CHECK(Revision>0), CurrentVersion int NOT NULL DEFAULT 1,
  CreatedAt datetimeoffset(7) NOT NULL DEFAULT SYSDATETIMEOFFSET());
 CREATE UNIQUE INDEX UX_BillingFree ON billing.Plans(IsFree) WHERE IsFree=1;
 CREATE TABLE billing.PlanVersions (
  PlanId uniqueidentifier NOT NULL REFERENCES billing.Plans(Id), Number int NOT NULL,
  Name nvarchar(100) NOT NULL, Description nvarchar(1000) NOT NULL, TierOrder int NOT NULL CHECK(TierOrder>=0),
  TrialDays int NOT NULL CHECK(TrialDays IN(0,7)), MaxActiveSessions int NOT NULL CHECK(MaxActiveSessions BETWEEN 1 AND 1000),
  IsPublic bit NOT NULL, PublishedAt datetimeoffset(7) NULL, CreatedAt datetimeoffset(7) NOT NULL DEFAULT SYSDATETIMEOFFSET(),
  PRIMARY KEY(PlanId,Number));
 CREATE TABLE billing.PlanPrices (
  Id uniqueidentifier NOT NULL PRIMARY KEY, PlanId uniqueidentifier NOT NULL, PlanVersion int NOT NULL,
  IntervalMonths int NOT NULL CHECK(IntervalMonths IN(1,3,12)), Currency char(3) NOT NULL CHECK(Currency='INR'),
  Amount decimal(19,2) NULL CHECK(Amount>0), IsActive bit NOT NULL,
  CreatedAt datetimeoffset(7) NOT NULL DEFAULT SYSDATETIMEOFFSET(),
  FOREIGN KEY(PlanId,PlanVersion) REFERENCES billing.PlanVersions(PlanId,Number),
  CHECK(Amount IS NOT NULL OR IsActive=0));
 CREATE UNIQUE INDEX UX_BillingOfferedPrice ON billing.PlanPrices(PlanId,PlanVersion,IntervalMonths,Currency) WHERE IsActive=1;
 CREATE TABLE billing.Subscriptions (
  Id uniqueidentifier NOT NULL PRIMARY KEY, UserId uniqueidentifier NOT NULL UNIQUE REFERENCES dbo.Users(Id),
  PlanId uniqueidentifier NOT NULL, PlanVersion int NOT NULL, Status nvarchar(20) NOT NULL CHECK(Status IN('Free','Trialing','Active')),
  TrialEndsAt datetimeoffset(7) NULL, CurrentPeriodStart datetimeoffset(7) NULL, CurrentPeriodEnd datetimeoffset(7) NULL,
  CancelAtPeriodEnd bit NOT NULL DEFAULT 0, ScheduledPlanId uniqueidentifier NULL, ScheduledPlanVersion int NULL,
  PlanPriceId uniqueidentifier NULL REFERENCES billing.PlanPrices(Id), NetPaidAmount decimal(19,2) NULL CHECK(NetPaidAmount>=0),
  PaidServiceReference nvarchar(200) NULL, PaidCurrency char(3) NULL, PaidIntervalMonths int NULL CHECK(PaidIntervalMonths IN(1,3,12)),
  ProviderSubscriptionId nvarchar(200) NULL,
  Revision int NOT NULL DEFAULT 1,
  FOREIGN KEY(PlanId,PlanVersion) REFERENCES billing.PlanVersions(PlanId,Number),
  FOREIGN KEY(ScheduledPlanId,ScheduledPlanVersion) REFERENCES billing.PlanVersions(PlanId,Number),
  CHECK((Status='Free' AND TrialEndsAt IS NULL AND CurrentPeriodStart IS NULL AND CurrentPeriodEnd IS NULL)
	OR (Status='Trialing' AND TrialEndsAt IS NOT NULL AND CurrentPeriodStart IS NULL AND CurrentPeriodEnd IS NULL)
	OR (Status='Active' AND CurrentPeriodStart IS NOT NULL AND CurrentPeriodEnd>CurrentPeriodStart)),
  CHECK((ScheduledPlanId IS NULL AND ScheduledPlanVersion IS NULL) OR (ScheduledPlanId IS NOT NULL AND ScheduledPlanVersion IS NOT NULL)));
 CREATE TABLE billing.TrialClaims (
  UserId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.Users(Id),
  SubscriptionId uniqueidentifier NOT NULL REFERENCES billing.Subscriptions(Id),
  ClaimedAt datetimeoffset(7) NOT NULL, EndsAt datetimeoffset(7) NOT NULL, CHECK(EndsAt>ClaimedAt));
 CREATE TABLE billing.Coupons (
  Id uniqueidentifier NOT NULL PRIMARY KEY, Code nvarchar(50) NOT NULL UNIQUE,
  DiscountType nvarchar(20) NOT NULL CHECK(DiscountType IN('Percentage','FixedAmount')),
  Value decimal(19,2) NOT NULL CHECK(Value>0), Currency char(3) NULL CHECK(Currency='INR'),
  StartsAt datetimeoffset(7) NOT NULL, EndsAt datetimeoffset(7) NULL,
  MaxRedemptions int NULL CHECK(MaxRedemptions>0), MaxPerUser int NOT NULL CHECK(MaxPerUser BETWEEN 1 AND 1000),
  IsActive bit NOT NULL DEFAULT 0, Revision int NOT NULL DEFAULT 1,
  CHECK(EndsAt IS NULL OR EndsAt>StartsAt),
  CHECK((DiscountType='Percentage' AND Value<=100 AND Currency IS NULL) OR (DiscountType='FixedAmount' AND Currency IS NOT NULL)));
 -- No public operation inserts a redemption until verified settlement is implemented.
 CREATE TABLE billing.CouponRedemptions (
  Id uniqueidentifier NOT NULL PRIMARY KEY, CouponId uniqueidentifier NOT NULL REFERENCES billing.Coupons(Id),
  UserId uniqueidentifier NOT NULL REFERENCES dbo.Users(Id), AppliedAt datetimeoffset(7) NOT NULL);
 CREATE INDEX IX_BillingRedemptions ON billing.CouponRedemptions(CouponId,UserId);
 CREATE TABLE billing.Quotes (
  Id uniqueidentifier NOT NULL PRIMARY KEY, UserId uniqueidentifier NOT NULL REFERENCES dbo.Users(Id),
  SubscriptionId uniqueidentifier NOT NULL REFERENCES billing.Subscriptions(Id), SubscriptionRevision int NOT NULL,
  PlanPriceId uniqueidentifier NOT NULL REFERENCES billing.PlanPrices(Id), CouponId uniqueidentifier NULL REFERENCES billing.Coupons(Id),
  CreatedAt datetimeoffset(7) NOT NULL, ExpiresAt datetimeoffset(7) NOT NULL,
  Snapshot nvarchar(max) NOT NULL CHECK(ISJSON(Snapshot)=1),
  Inputs nvarchar(max) NOT NULL CHECK(ISJSON(Inputs)=1));
 CREATE TABLE billing.Events (
  Id bigint IDENTITY PRIMARY KEY, UserId uniqueidentifier NULL REFERENCES dbo.Users(Id),
  ActorId uniqueidentifier NULL REFERENCES dbo.Users(Id), Action nvarchar(100) NOT NULL,
  OccurredAt datetimeoffset(7) NOT NULL, Details nvarchar(1000) NOT NULL);
 CREATE INDEX IX_BillingEventsUser ON billing.Events(UserId,OccurredAt);
END;
DECLARE @Seeds TABLE(Code nvarchar(50), Name nvarchar(100), TierOrder int, TrialDays int, SessionLimit int);
INSERT @Seeds VALUES ('FREE','Free',0,0,1),('BASIC','Basic',10,0,1),('PROFESSIONAL','Professional',20,7,2),('BUSINESS','Business',30,0,5),('ENTERPRISE','Enterprise',40,0,10);
INSERT billing.Plans(Id,Code,IsFree) SELECT NEWID(),s.Code,CASE WHEN s.Code='FREE' THEN 1 ELSE 0 END FROM @Seeds s WHERE NOT EXISTS(SELECT 1 FROM billing.Plans p WHERE p.Code=s.Code);
INSERT billing.PlanVersions(PlanId,Number,Name,Description,TierOrder,TrialDays,MaxActiveSessions,IsPublic,PublishedAt)
 SELECT p.Id,1,s.Name,N'Initial configurable concurrent-session entitlement; paid prices require administrator approval.',s.TierOrder,s.TrialDays,s.SessionLimit,1,SYSDATETIMEOFFSET()
 FROM @Seeds s JOIN billing.Plans p ON p.Code=s.Code WHERE NOT EXISTS(SELECT 1 FROM billing.PlanVersions v WHERE v.PlanId=p.Id);
INSERT billing.PlanPrices(Id,PlanId,PlanVersion,IntervalMonths,Currency,Amount,IsActive)
 SELECT NEWID(),p.Id,1,i.Months,'INR',NULL,0 FROM billing.Plans p CROSS JOIN(VALUES(1),(3),(12))i(Months)
 WHERE p.Code IN('BASIC','PROFESSIONAL','BUSINESS','ENTERPRISE') AND NOT EXISTS(SELECT 1 FROM billing.PlanPrices q WHERE q.PlanId=p.Id AND q.IntervalMonths=i.Months);
EXEC(N'CREATE OR ALTER TRIGGER billing.ProtectQuoteSnapshots ON billing.Quotes INSTEAD OF UPDATE, DELETE AS
BEGIN
 SET NOCOUNT ON;
 THROW 50012, ''Issued estimate snapshots are immutable.'', 1;
END');
EXEC(N'CREATE OR ALTER TRIGGER billing.ProtectPriceAmounts ON billing.PlanPrices AFTER UPDATE, DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id=d.Id
   WHERE i.Id IS NULL OR i.PlanId<>d.PlanId OR i.PlanVersion<>d.PlanVersion OR i.IntervalMonths<>d.IntervalMonths
      OR i.Currency<>d.Currency OR i.CreatedAt<>d.CreatedAt OR i.Amount<>d.Amount
      OR (i.Amount IS NULL AND d.Amount IS NOT NULL) OR (i.Amount IS NOT NULL AND d.Amount IS NULL))
  THROW 50013, ''Price definitions are immutable; create a new offer instead.'', 1;
END');
EXEC(N'CREATE OR ALTER TRIGGER billing.ProtectPublishedVersions ON billing.PlanVersions AFTER UPDATE, DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM deleted WHERE PublishedAt IS NOT NULL)
  THROW 50014, ''Published entitlement versions are immutable.'', 1;
END');
EXEC(N'CREATE OR ALTER TRIGGER billing.ProtectTrialClaims ON billing.TrialClaims INSTEAD OF UPDATE, DELETE AS
BEGIN
 SET NOCOUNT ON;
 THROW 50015, ''Lifetime trial claims are immutable.'', 1;
END');
COMMIT TRANSACTION;
