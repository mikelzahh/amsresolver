using System.Security.Cryptography;
using System.Text;

namespace AMSResolver.Service;

public enum AccessRole
{
    Viewer,
    Operator,
    Admin
}

public sealed class AccessControlOptions
{
    public bool AllowLocalWithoutKey { get; set; } = true;
    public bool TrustLocalProxyIdentity { get; set; }
    public string? AdminApiKey { get; set; }
    public string? OperatorApiKey { get; set; }
}

public sealed record AccessDescriptor(
    string Role,
    bool CanAddNotes,
    bool CanManageMaintenance,
    bool CanEditProfiles,
    string? Actor = null);

public sealed class AccessGuard(AccessControlOptions options, bool editProfilesEnabled)
{
    public const string KeyHeader = "X-AMSResolver-Key";
    public const string EditHeader = "X-AMSResolver-Edit";

    public AccessRole ResolveRole(HttpContext context)
    {
        var providedKey = context.Request.Headers[KeyHeader].FirstOrDefault();
        if (!string.IsNullOrEmpty(providedKey))
        {
            if (KeyMatches(providedKey, options.AdminApiKey))
                return AccessRole.Admin;
            if (KeyMatches(providedKey, options.OperatorApiKey))
                return AccessRole.Operator;
            return AccessRole.Viewer;
        }

        if (options.AllowLocalWithoutKey && EndpointHelpers.IsLocalProfileRequest(context))
            return AccessRole.Admin;

        return AccessRole.Viewer;
    }

    public bool CanAddNotes(HttpContext context) =>
        HasEditHeader(context) && ResolveRole(context) is AccessRole.Operator or AccessRole.Admin;

    public bool CanManageMaintenance(HttpContext context) =>
        HasEditHeader(context) && ResolveRole(context) == AccessRole.Admin;

    public bool CanEditProfiles(HttpContext context) =>
        editProfilesEnabled && HasEditHeader(context) && ResolveRole(context) == AccessRole.Admin;

    public string ResolveActor(HttpContext context)
    {
        if (context.User.Identity is { IsAuthenticated: true, Name.Length: > 0 } identity)
            return identity.Name;
        if (options.TrustLocalProxyIdentity && EndpointHelpers.IsLocalProfileRequest(context))
        {
            var forwarded = context.Request.Headers["X-Forwarded-User"].FirstOrDefault()?.Trim();
            if (!string.IsNullOrEmpty(forwarded) && forwarded.Length <= 80)
                return forwarded;
        }
        return ResolveRole(context).ToString().ToLowerInvariant();
    }

    public AccessDescriptor DescribeAccess(HttpContext context)
    {
        var role = ResolveRole(context);
        return new AccessDescriptor(
            role.ToString().ToLowerInvariant(),
            role is AccessRole.Operator or AccessRole.Admin,
            role == AccessRole.Admin,
            editProfilesEnabled && role == AccessRole.Admin,
            ResolveActor(context));
    }

    private static bool HasEditHeader(HttpContext context) =>
        context.Request.Headers[EditHeader] == "1";

    private static bool KeyMatches(string provided, string? expected)
    {
        if (string.IsNullOrWhiteSpace(expected))
            return false;
        var a = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}
