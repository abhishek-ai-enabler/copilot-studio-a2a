using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace CopilotStudioA2A.Services;

public sealed record CallerIdentity(string OwnerKey, string AccessToken)
{
    public static bool IsAuthorized(ClaimsPrincipal principal, EntraSettings settings) =>
        principal.Identity?.IsAuthenticated == true &&
        string.Equals(principal.FindFirstValue("tid"), settings.TenantId, StringComparison.OrdinalIgnoreCase) &&
        Guid.TryParse(principal.FindFirstValue("oid"), out _) &&
        principal.FindAll("scp").SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Contains(settings.RequiredScope, StringComparer.Ordinal);

    public static CallerIdentity FromRequest(HttpContext context, EntraSettings settings)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (!IsAuthorized(context.User, settings) || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("A delegated user access token with the invocation scope is required.");
        var owner = $"{Guid.Parse(context.User.FindFirstValue("tid")!)}/{Guid.Parse(context.User.FindFirstValue("oid")!)}";
        return new CallerIdentity(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(owner))), header[7..].Trim());
    }

    public override string ToString() => nameof(CallerIdentity);
}
