using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using A2A;
using CopilotStudioA2A.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CopilotStudioA2A.Tests;

public sealed class SdkContractTests
{
    [Fact]
    public async Task Official_a2a_client_can_discover_send_and_continue()
    {
        var app = new BridgeFixture();
        try
        {
            using var http = app.AuthenticatedClient();
            var card = await new A2ACardResolver(http.BaseAddress!, http).GetAgentCardAsync();
            Assert.Equal("1.0", Assert.Single(card.SupportedInterfaces).ProtocolVersion);
            var client = new A2AClient(new Uri(http.BaseAddress!, "/a2a/copilot-studio"), http);
            var result = await client.SendMessageAsync(new SendMessageRequest
            {
                Message = new Message { Role = Role.User, MessageId = "sdk-1", Parts = [Part.FromText("first")] }
            });
            Assert.Equal("Answer one\nAnswer two", Assert.Single(result.Message!.Parts).Text);
            var next = await client.SendMessageAsync(new SendMessageRequest
            {
                Message = new Message { Role = Role.User, MessageId = "sdk-2", ContextId = result.Message.ContextId, Parts = [Part.FromText("second")] }
            });
            Assert.Equal(result.Message.ContextId, next.Message!.ContextId);
            Assert.Equal(1, app.Backend.Starts);
        }
        finally { await app.CleanAsync(); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Official_copilot_sdk_consumes_bounded_sse_and_resumes_conversation(bool explicitConnection, bool adaptiveCard)
    {
        const string channelUrl = "https://111111111111111111111111111111.11.environment.api.powerplatform.com/copilotstudio/dataverse-backed/authenticated/bots/test_agent/conversations?api-version=2022-03-01-preview";
        var settings = new BridgeSettings
        {
            CopilotStudio = new CopilotSettings
            {
                EnvironmentId = BridgeFixture.Tenant, SchemaName = "test_agent",
                ConnectionUrl = explicitConnection ? channelUrl : null,
                RenderAdaptiveCardText = adaptiveCard
            }
        };
        var upstream = new StubHttpHandler { AdaptiveCard = adaptiveCard };
        var tokens = new FakeTokens();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(settings);
        services.AddTransient<CopilotResponseHandler>();
        services.AddHttpClient(CopilotTransportFactory.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => upstream).AddHttpMessageHandler<CopilotResponseHandler>().RemoveAllLoggers();
        using var provider = services.BuildServiceProvider();
        var factory = new CopilotTransportFactory(settings, provider.GetRequiredService<IHttpClientFactory>(), tokens);
        var conversation = new CopilotConversation(settings, factory);
        string? savedId = null;
        var result = await conversation.ExecuteAsync(new ConversationTurn("context", null), new CallerIdentity("owner", "fake-user-token"),
            "first question", id => { savedId = id; return Task.CompletedTask; }, default);
        Assert.Equal("SDK answer one\nSDK answer two", result);
        Assert.Equal("real-sdk-conversation", savedId);
        await conversation.ExecuteAsync(new ConversationTurn("context", savedId), new CallerIdentity("owner", "fake-user-token"),
            "follow-up", _ => throw new InvalidOperationException("Must not restart"), default);
        Assert.Equal(3, upstream.Bodies.Count);
        Assert.Equal(explicitConnection ? 0 : 2, upstream.Discoveries);
        if (explicitConnection)
        {
            Assert.Equal(channelUrl, upstream.PostUrls[0]);
            Assert.All(upstream.PostUrls.Skip(1), url =>
                Assert.Contains("/conversations/real-sdk-conversation", url));
        }
        using var firstBody = JsonDocument.Parse(upstream.Bodies[1]);
        using var followUpBody = JsonDocument.Parse(upstream.Bodies[2]);
        Assert.Equal("first question", firstBody.RootElement.GetProperty("activity").GetProperty("text").GetString());
        Assert.Equal("follow-up", followUpBody.RootElement.GetProperty("activity").GetProperty("text").GetString());
        Assert.All(tokens.Scopes, scope => Assert.Equal("https://api.powerplatform.com/.default", scope));
        Assert.All(upstream.Authorization, header => Assert.Equal("Bearer fake-delegated-token", header));
    }

    [Theory]
    [InlineData(200, 1025)]
    [InlineData(503, 10)]
    [InlineData(401, 10)]
    [InlineData(403, 10)]
    public async Task Upstream_errors_and_oversized_payloads_fail_without_retry(int status, int bytes)
    {
        var upstream = new StubHttpHandler { Status = status, Bytes = bytes };
        using var handler = new CopilotResponseHandler(
            new BridgeSettings { Limits = new LimitSettings { MaxResponseBytes = 1024 } }, NullLogger<CopilotResponseHandler>.Instance)
        {
            InnerHandler = upstream
        };
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.PostAsync("https://offline.invalid", new StringContent("{}")));
        Assert.Single(upstream.Bodies);
    }

    [Theory]
    [InlineData("""{"error":{"code":"AccessDenied","message":"private-provider-details"}}""", "AccessDenied")]
    [InlineData("""{"error":{"code":"unsafe code\nprivate-provider-details"}}""", "unavailable")]
    [InlineData("{not-json", "invalid_json")]
    public async Task Upstream_diagnostics_identify_operation_without_logging_provider_body(string body, string code)
    {
        var logger = new RecordingLogger();
        using var handler = new CopilotResponseHandler(new BridgeSettings(), logger)
        {
            InnerHandler = new StubHttpHandler { Status = 403, ErrorJson = body }
        };
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.PostAsync("https://offline.invalid/conversations", new StringContent("{}")));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Contains("startup", error.Message);
        Assert.Equal($"Copilot Studio startup failed: HTTP 403, code {code}, request unavailable.", Assert.Single(logger.Messages));
        Assert.DoesNotContain("private-provider-details", error.Message);
    }

    [Fact]
    public async Task Matching_channel_configuration_is_valid_and_has_an_isolated_target_key()
    {
        var app = new BridgeFixture();
        try
        {
            using var client = app.CreateClient();
            var discoveryKey = app.Services.GetRequiredService<BridgeSettings>().TargetKey;
            var channelApp = new BridgeFixture();
            try
            {
                channelApp.Overrides["CopilotStudio:ConnectionUrl"] =
                    "https://111111111111111111111111111111.11.environment.api.powerplatform.com/copilotstudio/dataverse-backed/authenticated/bots/test_standard_agent/conversations?api-version=2022-03-01-preview";
                using var channelClient = channelApp.CreateClient();
                var response = await channelClient.GetAsync("/health/ready");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.NotEqual(discoveryKey, channelApp.Services.GetRequiredService<BridgeSettings>().TargetKey);
            }
            finally { await channelApp.CleanAsync(); }
        }
        finally { await app.CleanAsync(); }
    }

    [Theory]
    [InlineData("CopilotStudio:AzureAd:TenantId", "not-a-guid")]
    [InlineData("A2A:AgentUrl", "https://example.org/wrong-path")]
    [InlineData("Limits:TimeoutSeconds", "0")]
    [InlineData("CopilotStudio:Cloud", "Gov")]
    [InlineData("CopilotStudio:ConnectionMode", "DirectLine")]
    [InlineData("CopilotStudio:ConnectionUrl", "http://offline.invalid/conversations")]
    [InlineData("CopilotStudio:ConnectionUrl", "https://111111111111111111111111111111.11.environment.api.powerplatform.com/copilotstudio/dataverse-backed/authenticated/bots/wrong_agent/conversations?api-version=2022-03-01-preview")]
    [InlineData("CopilotStudio:ConnectionUrl", "https://111111111111111111111111111111.11.environment.api.powerplatform.com/copilotstudio/dataverse-backed/authenticated/bots/test_standard_agent/conversations?api-version=2022-03-01-preview&token=unsafe")]
    [InlineData("CopilotStudio:ConnectionUrl", "https://user@111111111111111111111111111111.11.environment.api.powerplatform.com/copilotstudio/dataverse-backed/authenticated/bots/test_standard_agent/conversations?api-version=2022-03-01-preview")]
    [InlineData("CopilotStudio:ConnectionUrl", "https://111111111111111111111111111111.11.environment.api.powerplatform.com:444/copilotstudio/dataverse-backed/authenticated/bots/test_standard_agent/conversations?api-version=2022-03-01-preview")]
    [InlineData("CopilotStudio:ConnectionUrl", "https://111111111111111111111111111111.11.environment.api.powerplatform.com/copilotstudio/dataverse-backed/authenticated/bots/test_standard_agent/conversations?api-version=2022-03-01-preview#fragment")]
    public async Task Invalid_configuration_fails_before_listening(string key, string value)
    {
        var app = new BridgeFixture();
        try
        {
            app.Overrides[key] = value;
            await Assert.ThrowsAsync<InvalidOperationException>(() => Task.Run(() => app.CreateClient()));
            Assert.Empty(app.Backend.Sent);
        }
        finally { await app.CleanAsync(); }
    }

    private sealed class FakeTokens : IDelegatedTokenProvider
    {
        public List<string> Scopes { get; } = [];
        public Task<string> GetAsync(string scope, CallerIdentity caller, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal("fake-user-token", caller.AccessToken);
            Scopes.Add(scope);
            return Task.FromResult("fake-delegated-token");
        }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public List<string> PostUrls { get; } = [];
        public List<string?> Authorization { get; } = [];
        public int Discoveries { get; private set; }
        public int Status { get; init; } = 200;
        public int? Bytes { get; init; }
        public string? ErrorJson { get; init; }
        public bool AdaptiveCard { get; init; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorization.Add(request.Headers.Authorization?.ToString());
            if (request.Method == HttpMethod.Get)
            {
                Discoveries++;
                var origin = request.RequestUri!.GetLeftPart(UriPartial.Authority);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        createConversation = origin + "/conversations",
                        executeTurn = origin + "/conversations/{conversationId}",
                        continueTurn = origin + "/conversations/{conversationId}/continue"
                    })
                };
            }
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            PostUrls.Add(request.RequestUri!.AbsoluteUri);
            var data = Bytes is { } bytes ? new string('x', bytes) : Bodies.Count == 1
                ? "event: activity\ndata: {\"type\":\"message\",\"text\":\"Greeting\",\"conversation\":{\"id\":\"real-sdk-conversation\"}}\n\n"
                : AdaptiveCard
                ? "event: activity\ndata: {\"type\":\"message\",\"attachments\":[{\"contentType\":\"application/vnd.microsoft.card.adaptive\",\"content\":{\"type\":\"AdaptiveCard\",\"version\":\"1.5\",\"body\":[{\"type\":\"TextBlock\",\"text\":\"SDK answer one\"},{\"type\":\"TextBlock\",\"text\":\"SDK answer two\"}]}}],\"conversation\":{\"id\":\"real-sdk-conversation\"}}\n\n"
                : "event: activity\ndata: {\"type\":\"message\",\"text\":\"SDK answer one\",\"conversation\":{\"id\":\"real-sdk-conversation\"}}\n\n" +
                  "event: activity\ndata: {\"type\":\"message\",\"text\":\"SDK answer two\",\"conversation\":{\"id\":\"real-sdk-conversation\"}}\n\n";
            var content = new StringContent(ErrorJson ?? data, Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue(ErrorJson is null ? "text/event-stream" : "application/json");
            return new HttpResponseMessage((HttpStatusCode)Status) { Content = content };
        }
    }

    private sealed class RecordingLogger : ILogger<CopilotResponseHandler>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
