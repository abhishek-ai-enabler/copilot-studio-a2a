using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Agents.Core.Models;
using Microsoft.Identity.Client;
using Activity = Microsoft.Agents.Core.Models.Activity;

namespace CopilotStudioA2A.Tests;

public sealed class AuthenticationFlowTests : IAsyncLifetime
{
    private readonly BridgeFixture _app = new();
    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => _app.CleanAsync();

    [Theory]
    [InlineData("invalid_client", "OBO credential")]
    [InlineData("invalid_grant", "sign-in")]
    [InlineData("interaction_required", "sign-in")]
    [InlineData("consent_required", "consent")]
    [InlineData("invalid_scope", "Power Platform")]
    public async Task Token_failures_identify_the_boundary_without_exposing_provider_details(string error, string expected)
    {
        _app.Backend.OnStart = _ => throw new MsalServiceException(error, "private-provider-error");
        using var client = _app.AuthenticatedClient();
        var response = await ProtocolTests.SendAsync(client, ProtocolTests.Request());
        Assert.Equal(-32006, response.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Contains(expected, response.GetProperty("error").GetProperty("message").GetString());
        Assert.DoesNotContain("private-provider-error", response.ToString());
        Assert.DoesNotContain(client.DefaultRequestHeaders.Authorization!.Parameter!, response.ToString());
        Assert.False(response.TryGetProperty("result", out _));
        Assert.Empty(_app.Backend.Sent);
    }

    private static Activity Challenge(string resource = BridgeFixture.Audience) => new()
    {
        Type = "message",
        Text = "Sign in first",
        Conversation = new ConversationAccount { Id = "sso-conversation" },
        Attachments = [new Attachment
        {
            ContentType = OAuthCard.ContentType,
            Content = new OAuthCard
            {
                ConnectionName = "approved-connection",
                TokenExchangeResource = new TokenExchangeResource { Id = "exchange-1", Uri = resource }
            }
        }]
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Confirmed_sso_preserves_post_auth_response_and_never_resends_user_input(bool atStartup)
    {
        if (atStartup) _app.Backend.OnStart = _ => Task.FromResult<List<IActivity>>([Challenge()]);
        _app.Backend.OnSend = (_, activity, _) => Task.FromResult<List<IActivity>>(
            activity.Type == "invoke"
                ? [new Activity { Type = "invokeResponse", Value = new { status = 200 } },
                   new Activity { Type = "message", Text = "Authenticated response" }]
                : atStartup ? [new Activity { Type = "message", Text = "Authenticated response" }] : [Challenge()]);
        using var client = _app.AuthenticatedClient();
        var result = await ProtocolTests.SendAsync(client, ProtocolTests.Request());
        Assert.Equal("Authenticated response", result.GetProperty("result").GetProperty("message").GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Single(_app.Backend.Sent, s => s.Activity.Type == "message");
        var exchange = Assert.Single(_app.Backend.Sent, s => s.Activity.Type == "invoke").Activity;
        Assert.Equal("signin/tokenExchange", exchange.Name);
        var value = Assert.IsType<TokenExchangeInvokeRequest>(exchange.Value);
        Assert.Equal("approved-connection", value.ConnectionName);
        Assert.Equal("exchange-1", value.Id);
        Assert.Equal(client.DefaultRequestHeaders.Authorization!.Parameter, value.Token);
    }

    [Theory]
    [InlineData("resource")]
    [InlineData("disabled")]
    [InlineData("denied")]
    [InlineData("unconfirmed")]
    [InlineData("error")]
    [InlineData("repeated")]
    public async Task Unapproved_or_failed_sso_is_explicit_and_not_retried(string scenario)
    {
        if (scenario == "disabled") _app.Overrides["CopilotStudio:SsoConnectionName"] = "";
        _app.Backend.OnSend = (_, activity, _) =>
        {
            if (activity.Type != "invoke") return Task.FromResult<List<IActivity>>([Challenge(scenario == "resource" ? "api://unapproved" : BridgeFixture.Audience)]);
            if (scenario == "error") throw new HttpRequestException("private-provider-error", null, HttpStatusCode.BadGateway);
            return Task.FromResult<List<IActivity>>(scenario switch
            {
                "unconfirmed" => [new Activity { Type = "message", Text = "not proof of authentication" }],
                "repeated" => [new Activity { Type = "invokeResponse", Value = new { status = 200 } }, Challenge()],
                _ => [new Activity { Type = "invokeResponse", Value = new { status = 412 } }]
            });
        };
        using var client = _app.AuthenticatedClient();
        var result = await ProtocolTests.SendAsync(client, ProtocolTests.Request());
        Assert.False(result.TryGetProperty("result", out _));
        Assert.Equal(scenario == "error" ? -32603 : -32006, result.GetProperty("error").GetProperty("code").GetInt32());
        Assert.DoesNotContain("private-provider-error", result.ToString());
        Assert.DoesNotContain(client.DefaultRequestHeaders.Authorization!.Parameter!, result.ToString());
        Assert.Equal(scenario is "disabled" or "resource" ? 1 : 2, _app.Backend.Sent.Count);
    }

    [Fact]
    public async Task Caller_cancellation_reaches_backend_without_replay()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _app.Backend.OnSend = async (_, _, ct) =>
        {
            entered.SetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { cancelled.SetResult(); }
            return [];
        };
        using var client = _app.AuthenticatedClient();
        using var cancellation = new CancellationTokenSource();
        var pending = client.PostAsJsonAsync("/a2a/copilot-studio", ProtocolTests.Request(), cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Single(_app.Backend.Sent);
    }

    [Fact]
    public async Task Concurrency_limit_rejects_new_work_but_health_remains_available()
    {
        _app.Overrides["Limits:ConcurrentRequests"] = "1";
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _app.Backend.OnSend = async (_, _, ct) =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(ct);
            return [new Activity { Type = "message", Text = "completed" }];
        };
        using var client = _app.AuthenticatedClient();
        var pending = ProtocolTests.SendAsync(client, ProtocolTests.Request());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        using var rejected = await client.PostAsJsonAsync("/a2a/copilot-studio", ProtocolTests.Request());
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        var health = await client.GetFromJsonAsync<JsonElement>("/health/ready");
        Assert.Equal("ready", health.GetProperty("status").GetString());
        release.SetResult();
        Assert.Equal("completed", (await pending).GetProperty("result").GetProperty("message").GetProperty("parts")[0].GetProperty("text").GetString());
    }
}
