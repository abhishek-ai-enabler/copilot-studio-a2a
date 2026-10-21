using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using A2A;

namespace CopilotStudioA2A.Services;

public sealed class BridgeSettings
{
    public CopilotSettings CopilotStudio { get; init; } = new();
    public CardSettings A2A { get; init; } = new();
    public StateSettings State { get; init; } = new();
    public LimitSettings Limits { get; init; } = new();

    public string TargetKey => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{CopilotStudio.AzureAd.TenantId}/{CopilotStudio.AzureAd.ClientId}/{CopilotStudio.EnvironmentId}/{CopilotStudio.SchemaName}" +
        (string.IsNullOrEmpty(CopilotStudio.ConnectionUrl) ? "" : $"/{CopilotStudio.ConnectionUrl}"))));

    public void Validate(bool development)
    {
        var errors = new List<string>();
        var auth = CopilotStudio.AzureAd;
        if (!Guid.TryParse(auth.TenantId, out _)) errors.Add("CopilotStudio:AzureAd:TenantId must be a tenant GUID.");
        if (!Guid.TryParse(auth.ClientId, out _)) errors.Add("CopilotStudio:AzureAd:ClientId must be an application GUID.");
        if (string.IsNullOrWhiteSpace(auth.Audience) || !Uri.TryCreate(auth.Audience, UriKind.Absolute, out _))
            errors.Add("CopilotStudio:AzureAd:Audience must be the adapter's Application ID URI.");
        if (!Regex.IsMatch(auth.RequiredScope, @"^[A-Za-z][A-Za-z0-9_.-]{0,99}$"))
            errors.Add("CopilotStudio:AzureAd:RequiredScope must be the exposed delegated scope name.");
        if (string.IsNullOrWhiteSpace(auth.ClientSecret) == string.IsNullOrWhiteSpace(auth.CertificatePath))
            errors.Add("Configure exactly one AzureAd:ClientSecret or AzureAd:CertificatePath for OBO.");
        if (!Regex.IsMatch(CopilotStudio.EnvironmentId, @"^(Default-)?[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$"))
            errors.Add("CopilotStudio:EnvironmentId must be a Power Platform environment ID.");
        if (!Regex.IsMatch(CopilotStudio.SchemaName, @"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,199}$"))
            errors.Add("CopilotStudio:SchemaName must be the published Standard Harness agent's schema name.");
        if (!string.IsNullOrEmpty(CopilotStudio.ConnectionUrl))
        {
            var environment = CopilotStudio.EnvironmentId.Replace("-", "").ToLowerInvariant();
            var host = environment.Length > 2
                ? $"{environment[..^2]}.{environment[^2..]}.environment.api.powerplatform.com"
                : "";
            if (!Uri.TryCreate(CopilotStudio.ConnectionUrl, UriKind.Absolute, out var connection) ||
                connection.Scheme != "https" || !connection.IsDefaultPort ||
                !string.IsNullOrEmpty(connection.UserInfo) || !string.IsNullOrEmpty(connection.Fragment) ||
                !string.Equals(connection.Host, host, StringComparison.OrdinalIgnoreCase) ||
                connection.AbsolutePath != $"/copilotstudio/dataverse-backed/authenticated/bots/{CopilotStudio.SchemaName}/conversations" ||
                connection.Query != "?api-version=2022-03-01-preview")
                errors.Add("CopilotStudio:ConnectionUrl must be the HTTPS Microsoft 365 Agents SDK channel URL for the configured environment and schema, with api-version=2022-03-01-preview.");
        }
        if (!Uri.TryCreate(A2A.AgentUrl, UriKind.Absolute, out var url) ||
            !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment) ||
            (url.Scheme != "https" && !(development && url.Scheme == "http" && url.IsLoopback)) ||
            url.AbsolutePath.TrimEnd('/') != AgentCardFactory.Endpoint)
            errors.Add($"A2A:AgentUrl must be an HTTPS URL ending in {AgentCardFactory.Endpoint} (loopback HTTP is development-only).");
        if (string.IsNullOrWhiteSpace(A2A.AgentName) || string.IsNullOrWhiteSpace(A2A.AgentDescription) ||
            string.IsNullOrWhiteSpace(A2A.AgentVersion))
            errors.Add("A2A name, description and version are required.");
        if (A2A.Skills.Count == 0 || A2A.Skills.Any(s => string.IsNullOrWhiteSpace(s.Id) ||
            string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.Description) || s.Tags.Count == 0) ||
            A2A.Skills.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count() != A2A.Skills.Count)
            errors.Add("A2A:Skills must contain reviewed skills with unique IDs, names, descriptions and tags.");
        if (string.IsNullOrWhiteSpace(State.Directory) || State.IdleMinutes is < 1 or > 1440 ||
            State.MaxConversations is < 1 or > 100000 || State.MaxReceipts is < 1 or > 1000000)
            errors.Add("State requires a directory, idle minutes 1-1440, conversations 1-100000 and receipts 1-1000000.");
        if (Limits.TimeoutSeconds is < 1 or > 300 || Limits.MaxInputCharacters is < 1 or > 1000000 ||
            Limits.MaxOutputCharacters is < 1 or > 1000000 || Limits.MaxActivities is < 1 or > 10000 ||
            Limits.MaxRequestBytes is < 1024 or > 10485760 || Limits.MaxResponseBytes is < 1024 or > 16777216 ||
            Limits.ConcurrentRequests is < 1 or > 100 || Limits.RequestsPerMinute is < 1 or > 10000)
            errors.Add("Limits are outside the supported bounded ranges.");
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
    }
}

public sealed class CopilotSettings
{
    public string EnvironmentId { get; init; } = "";
    public string SchemaName { get; init; } = "";
    public string? ConnectionUrl { get; init; }
    public string? SsoConnectionName { get; init; }
    public bool RenderAdaptiveCardText { get; init; }
    public EntraSettings AzureAd { get; init; } = new();
}

public sealed class EntraSettings
{
    public string TenantId { get; init; } = "";
    public string ClientId { get; init; } = "";
    public string Audience { get; init; } = "";
    public string RequiredScope { get; init; } = "Agent.Invoke";
    public string? ClientSecret { get; init; }
    public string? CertificatePath { get; init; }
    public string? CertificatePassword { get; init; }
    public string Authority => $"https://login.microsoftonline.com/{TenantId}/v2.0";
}

public sealed class CardSettings
{
    public string AgentName { get; init; } = "";
    public string AgentDescription { get; init; } = "";
    public string AgentVersion { get; init; } = "2.0.0";
    public string AgentUrl { get; init; } = "";
    public List<SkillSettings> Skills { get; init; } = [];
}

public sealed class SkillSettings
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public List<string> Tags { get; init; } = [];
    public List<string> Examples { get; init; } = [];
}

public sealed class StateSettings
{
    public string Directory { get; init; } = "data";
    public int IdleMinutes { get; init; } = 60;
    public int MaxConversations { get; init; } = 1000;
    public int MaxReceipts { get; init; } = 10000;
}

public sealed class LimitSettings
{
    public int TimeoutSeconds { get; init; } = 60;
    public int MaxInputCharacters { get; init; } = 16000;
    public int MaxOutputCharacters { get; init; } = 64000;
    public int MaxActivities { get; init; } = 256;
    public int MaxRequestBytes { get; init; } = 65536;
    public int MaxResponseBytes { get; init; } = 2097152;
    public int ConcurrentRequests { get; init; } = 8;
    public int RequestsPerMinute { get; init; } = 30;
}
