using System.ComponentModel.DataAnnotations;

namespace Application.Identity.Contracts;

public sealed class AdminPageQuery
{
    [Range(1, 100000)]
    public int Page { get; set; } = 1;

    [Range(1, 100)]
    public int PageSize { get; set; } = 20;

    public Guid? UserId { get; set; }
}

public sealed class AdminUserQuery
{
    [Range(1, 100000)]
    public int Page { get; set; } = 1;

    [Range(1, 100)]
    public int PageSize { get; set; } = 20;

    [StringLength(200, ErrorMessage = "Search must be at most 200 characters.")]
    public string? Search { get; set; }

    [Required, RegularExpression("^(name|contact|role|status|verification)$", ErrorMessage = "SortBy must be name, contact, role, status, or verification.")]
    public string SortBy { get; set; } = "name";

    [Required, RegularExpression("^(asc|desc)$", ErrorMessage = "SortDirection must be asc or desc.")]
    public string SortDirection { get; set; } = "asc";
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public sealed record AdminSummary(int TotalAccounts, int AdminAccounts, int GeneralAccounts,
    int PendingVerification, int ActivityLast24Hours);

public sealed record AdminUser(Guid Id, string UserId, string? Email, string? MobileNumber,
    bool IsActive, bool EmailVerified, bool MobileVerified, bool IsDevelopmentMobileAccount,
    bool VerificationPending, DateTimeOffset? LockoutEnd, IReadOnlyList<string> Roles, bool IsManagedAccount = false, int Revision = 0,
    string? FirstName = null, string? MiddleName = null, string? LastName = null);

public sealed record AdminActivity(long Id, Guid ActorId, string Actor, string Action,
    string? Method, string? Endpoint, int StatusCode, DateTimeOffset OccurredAt,
    Guid? TargetUserId = null, string? TargetUser = null, string? Details = null,
    string? DeviceType = null, string? Browser = null, string? OperatingSystem = null,
    string? IpAddress = null, string? ApplicationHost = null, string? Location = null,
    Guid? SessionId = null, string? Outcome = null, string? Reason = null, string? CorrelationId = null);
