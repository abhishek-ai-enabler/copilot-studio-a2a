using A2A;

namespace CopilotStudioA2A.Services;

public static class AgentCardFactory
{
    public const string Endpoint = "/a2a/copilot-studio";

    public static AgentCard Create(BridgeSettings settings)
    {
        var auth = settings.CopilotStudio.AzureAd;
        var scope = $"{auth.Audience.TrimEnd('/')}/{auth.RequiredScope}";
        return new AgentCard
        {
            Name = settings.A2A.AgentName,
            Description = settings.A2A.AgentDescription,
            Version = settings.A2A.AgentVersion,
            SupportedInterfaces = [new AgentInterface
            {
                Url = settings.A2A.AgentUrl,
                ProtocolBinding = "JSONRPC",
                ProtocolVersion = "1.0"
            }],
            Capabilities = new AgentCapabilities { Streaming = false, PushNotifications = false, ExtendedAgentCard = false },
            DefaultInputModes = ["text/plain"],
            DefaultOutputModes = ["text/plain"],
            Skills = settings.A2A.Skills.Select(s => new AgentSkill
            {
                Id = s.Id,
                Name = s.Name,
                Description = s.Description,
                Tags = s.Tags,
                Examples = s.Examples
            }).ToList(),
            SecuritySchemes = new()
            {
                ["entra"] = new SecurityScheme
                {
                    OAuth2SecurityScheme = new OAuth2SecurityScheme
                    {
                        Flows = new OAuthFlows
                        {
                            AuthorizationCode = new AuthorizationCodeOAuthFlow
                            {
                                AuthorizationUrl = $"https://login.microsoftonline.com/{auth.TenantId}/oauth2/v2.0/authorize",
                                TokenUrl = $"https://login.microsoftonline.com/{auth.TenantId}/oauth2/v2.0/token",
                                Scopes = new() { [scope] = "Invoke this Standard Harness agent as the signed-in user." }
                            }
                        }
                    }
                }
            },
            SecurityRequirements = [new SecurityRequirement
            {
                Schemes = new() { ["entra"] = new StringList { List = [scope] } }
            }]
        };
    }
}
