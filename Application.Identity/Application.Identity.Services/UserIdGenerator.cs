namespace Application.Identity.Services;

public static class UserIdGenerator
{
    public static string Generate() => $"user-{Guid.NewGuid():N}";
}
