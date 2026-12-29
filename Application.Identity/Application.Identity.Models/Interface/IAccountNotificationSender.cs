namespace Application.Identity.Interfaces;

public interface IAccountNotificationSender
{
    Task SendPasswordChangedAsync(string email, DateTimeOffset changedAt, CancellationToken cancellationToken);
}
