param(
	[string]$UserId = "sample.user",
	[ValidateSet("Super Admin", "Admin", "Manager", "Support", "Accountant", "User")]
	[string]$Role = "User"
)

$project = Join-Path $PSScriptRoot "..\..\Application.Identity\Application.Identity.csproj"
& dotnet run --project $project -- --provision-user $UserId $Role
exit $LASTEXITCODE
