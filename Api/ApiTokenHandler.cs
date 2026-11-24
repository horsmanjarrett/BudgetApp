using System.Security.Claims;
using System.Text.Encodings.Web;
using BudgetApp.Data;
using BudgetApp.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace BudgetApp.Api;

/// <summary>Signs in API requests that carry "Authorization: Bearer &lt;token&gt;" from a phone that signed in earlier.</summary>
public class ApiTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    DbFactories dbs) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiToken";
    public const string TokenIdClaim = "token_id";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();

        await using var db = await dbs.Real.CreateDbContextAsync();
        if (await UserAccounts.ValidateTokenAsync(db, header["Bearer ".Length..].Trim()) is not { } token)
            return AuthenticateResult.Fail("Unknown or expired token.");

        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, token.User.UserName),
            new Claim(ClaimTypes.NameIdentifier, token.AppUserId.ToString()),
            new Claim(TokenIdClaim, token.Id.ToString()),
        ], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}
