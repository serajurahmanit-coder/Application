-- Requires 010 and 012. Apply explicitly after backup; this does not enable checkout.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @StatusConstraint sysname;
SELECT @StatusConstraint=name FROM sys.check_constraints
 WHERE parent_object_id=OBJECT_ID(N'billing.Payments') AND parent_column_id=COLUMNPROPERTY(OBJECT_ID(N'billing.Payments'),N'Status','ColumnId');
IF @StatusConstraint IS NOT NULL AND @StatusConstraint<>N'CK_BillingPayments_Status'
BEGIN
 DECLARE @DropConstraint nvarchar(max)=N'ALTER TABLE billing.Payments DROP CONSTRAINT ' + QUOTENAME(@StatusConstraint);
 EXEC sys.sp_executesql @DropConstraint;
END;
IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'billing.Payments') AND name=N'CK_BillingPayments_Status')
 ALTER TABLE billing.Payments ADD CONSTRAINT CK_BillingPayments_Status CHECK(Status IN ('Created','Captured','Reconcile','Expired'));
IF OBJECT_ID(N'billing.RazorpayWebhookEvents', N'U') IS NULL
BEGIN
 CREATE TABLE billing.RazorpayWebhookEvents (
  EventId nvarchar(200) NOT NULL CONSTRAINT PK_RazorpayWebhookEvents PRIMARY KEY,
  PayloadHash binary(32) NOT NULL, ProcessedAt datetimeoffset(7) NOT NULL);
END;
COMMIT TRANSACTION;
