using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text;
using CopilotStudioA2A.Services;
using Microsoft.Agents.Core.Models;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Activity = Microsoft.Agents.Core.Models.Activity;

namespace CopilotStudioA2A.Tests;

public sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan amount) => _now += amount;
}

public sealed class BridgeFixture : WebApplicationFactory<Program>
{
    public const string Tenant = "11111111-1111-1111-1111-111111111111";
    public const string AppId = "22222222-2222-2222-2222-222222222222";
    public const string User = "33333333-3333-3333-3333-333333333333";
    public const string OtherUser = "44444444-4444-4444-4444-444444444444";
    public const string Audience = "api://" + AppId;
    private const string Issuer = "https://offline.invalid/tenant/v2.0";
    private static readonly SymmetricSecurityKey SigningKey = new(Encoding.UTF8.GetBytes(
        "offline-test-signing-key-not-a-real-credential-012345678901234567890123456789"));
    public string StateDirectory { get; } = Path.Combine(Path.GetTempPath(), "standard-a2a-tests-" + Guid.NewGuid().ToString("N"));
    public Dictionary<string, string?> Overrides { get; } = new();
    public FakeTransport Backend { get; } = new();
    public TestClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var values = new Dictionary<string, string?>
            {
                ["CopilotStudio:EnvironmentId"] = Tenant,
                ["CopilotStudio:SchemaName"] = "test_standard_agent",
                ["CopilotStudio:ConnectionUrl"] = "",
                ["CopilotStudio:AzureAd:TenantId"] = Tenant,
                ["CopilotStudio:AzureAd:ClientId"] = AppId,
                ["CopilotStudio:AzureAd:Audience"] = Audience,
                ["CopilotStudio:AzureAd:ClientSecret"] = "offline-placeholder-not-used",
                ["CopilotStudio:AzureAd:CertificatePath"] = "",
                ["CopilotStudio:SsoConnectionName"] = "approved-connection",
                ["CopilotStudio:RenderAdaptiveCardText"] = "false",
                ["CopilotStudio:ConnectionMode"] = "",
                ["CopilotStudio:EnableAuthPassthrough"] = "",
                ["CopilotStudio:Cloud"] = "",
                ["CopilotStudio:DirectConnectUrl"] = "",
                ["CopilotStudio:DirectLineSecret"] = "",
                ["CopilotStudio:TokenEndpoint"] = "",
                ["State:Directory"] = StateDirectory,
                ["Limits:RequestsPerMinute"] = "10000",
                ["Limits:TimeoutSeconds"] = "2",
                ["A2A:AgentUrl"] = "http://localhost:5173/a2a/copilot-studio"
            };
            foreach (var pair in Overrides) values[pair.Key] = pair.Value;
            configuration.AddInMemoryCollection(values);
        });
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ICopilotTransportFactory>();
            services.AddSingleton<ICopilotTransportFactory>(Backend);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Authority = null;
                var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                configuration.SigningKeys.Add(SigningKey);
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                options.TokenValidationParameters.ValidIssuer = Issuer;
                options.TokenValidationParameters.IssuerSigningKey = SigningKey;
            });
        });
    }

    public HttpClient AuthenticatedClient(string user = User, string scope = "Agent.Invoke", string audience = Audience,
        string tenant = Tenant, string issuer = Issuer, bool expired = false)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var claims = new[] { new Claim("tid", tenant), new Claim("oid", user), new Claim("scp", scope) };
        var token = new JwtSecurityToken(issuer, audience, claims,
            DateTime.UtcNow.AddMinutes(-10), DateTime.UtcNow.AddMinutes(expired ? -5 : 10),
            new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        client.DefaultRequestHeaders.Add("A2A-Version", "1.0");
        return client;
    }

    public async Task CleanAsync()
    {
        await DisposeAsync();
        if (Directory.Exists(StateDirectory)) Directory.Delete(StateDirectory, recursive: true);
    }
}

public sealed class FakeTransport : ICopilotTransport, ICopilotTransportFactory
{
    public ConcurrentQueue<(string Conversation, IActivity Activity)> Sent { get; } = new();
    public int Starts;
    public Func<string, IActivity, CancellationToken, Task<List<IActivity>>>? OnSend { get; set; }
    public Func<CancellationToken, Task<List<IActivity>>>? OnStart { get; set; }
    public ICopilotTransport Create(CallerIdentity caller, CancellationToken cancellationToken) => this;

    public async IAsyncEnumerable<IActivity> StartAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var id = "backend-" + Interlocked.Increment(ref Starts);
        var activities = OnStart is null
            ? [new Activity { Type = "message", Text = "Welcome, not the answer", Conversation = new ConversationAccount { Id = id } }]
            : await OnStart(cancellationToken);
        foreach (var activity in activities) yield return activity;
    }

    public async IAsyncEnumerable<IActivity> SendAsync(string conversationId, IActivity activity,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Sent.Enqueue((conversationId, activity));
        var replies = OnSend is null
            ? new List<IActivity> { new Activity { Type = "message", Text = "Answer one" }, new Activity { Type = "message", Text = "Answer two" } }
            : await OnSend(conversationId, activity, cancellationToken);
        foreach (var reply in replies) yield return reply;
    }
}
