using Application.Identity.Interfaces;

namespace Application.Identity.Services;

public sealed class DevelopmentMobileOtp : IDevelopmentMobileOtp
{
    public bool Enabled { get; }

    public DevelopmentMobileOtp(IConfiguration configuration, IHostEnvironment environment)
    {
        Enabled = configuration.GetValue<bool>("DevelopmentMobileOtp:Enabled");
        if (Enabled && !environment.IsDevelopment())
        {
            throw new InvalidOperationException("DevelopmentMobileOtp is only allowed in Development. Disable it before deploying.");
        }
    }
}
