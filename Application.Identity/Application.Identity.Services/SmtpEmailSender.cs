using System.Net;
using System.Net.Mail;
using Application.Identity.Interfaces;
using Microsoft.Extensions.Options;

namespace Application.Identity.Services;

public sealed class SmtpSettings
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string UserName { get; set; } = "";
    public string Password { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "Workspace";
}

public sealed class SmtpEmailSender(IOptions<SmtpSettings> options) : IEmailSender, IAccountNotificationSender
{
    public Task SendVerificationCodeAsync(string email, string code, TimeSpan validFor, CancellationToken cancellationToken)
    {
        var minutes = (int)Math.Ceiling(validFor.TotalMinutes);
        return SendAsync(email, $"{code} is your {options.Value.FromName} verification code", $"""
            Your verification code is {code}.

            It expires in {minutes} minutes. If you didn't create an account, you can ignore this email.
            Never share this code with anyone.
            """, cancellationToken);
    }

    public Task SendPasswordChangedAsync(string email, DateTimeOffset changedAt, CancellationToken cancellationToken) =>
        SendAsync(email, $"Your {options.Value.FromName} password was changed", $"""
            Your account password was changed from Profile at {changedAt:yyyy-MM-dd HH:mm:ss} UTC.
            Existing sessions have been revoked. Sign in with your new password.
            If you did not make this change, contact your workspace administrator immediately.
            Never share your password with anyone.
            """, cancellationToken);

    private async Task SendAsync(string email, string subject, string body, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.Host) || string.IsNullOrWhiteSpace(settings.UserName)
            || string.IsNullOrWhiteSpace(settings.Password) || string.IsNullOrWhiteSpace(settings.FromAddress))
        {
            throw new InvalidOperationException("SMTP is not configured. Set Smtp:UserName, Smtp:Password and Smtp:FromAddress.");
        }

        using var message = new MailMessage(new MailAddress(settings.FromAddress, settings.FromName), new MailAddress(email))
        {
            Subject = subject,
            Body = body
        };
        // Port 587 with EnableSsl uses STARTTLS, as required by Gmail.
        using var client = new SmtpClient(settings.Host, settings.Port)
        {
            EnableSsl = true,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
            Credentials = new NetworkCredential(settings.UserName, settings.Password),
            Timeout = 15_000
        };
        await client.SendMailAsync(message, cancellationToken);
    }
}
