namespace Application.Core.Models.Billing;

public static class BillingMessages
{
    public const string Payment = "Payments, card/UPI authorization and checkout are unavailable: no gateway or tax configuration exists. Quotes are estimates only, not payable invoices.";
    public const string TestPayment = "Razorpay TEST mode only. No recurring mandate or tax calculation is included; access starts after captured payment verification.";
}
