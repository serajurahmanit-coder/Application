namespace Application.Identity.Interfaces;

public interface IEmailSender
{
    Task SendVerificationCodeAsync(string email, string code, TimeSpan validFor, CancellationToken cancellationToken);
}
