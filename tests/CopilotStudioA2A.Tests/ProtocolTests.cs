using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using A2A;
using Microsoft.Agents.Core.Models;
using Activity = Microsoft.Agents.Core.Models.Activity;

namespace CopilotStudioA2A.Tests;

public sealed class ProtocolTests : IAsyncLifetime
{
    private readonly BridgeFixture _app = new();
    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => _app.CleanAsync();

    internal static object Request(string text = "question", string? context = null, string? id = null) => new
    {
        jsonrpc = "2.0",
        id = "rpc-id",
        method = "SendMessage",
        @params = new
        {
            message = new
            {
                role = "ROLE_USER",
                messageId = id ?? Guid.NewGuid().ToString("N"),
                contextId = context,
                parts = new[] { new { text } }
            }
        }
    };

    internal static async Task<JsonElement> SendAsync(HttpClient client, object request)
    {
        using var response = await client.PostAsJsonAsync("/a2a/copilot-studio", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Theory]
    [InlineData("/.well-known/agent-card.json")]
    [InlineData("/a2a/copilot-studio/.well-known/agent-card.json")]
    public async Task Discovery_is_public_versioned_and_describes_actual_auth(string path)
    {
        using var client = _app.CreateClient();
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var card = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("1.0", card.GetProperty("supportedInterfaces")[0].GetProperty("protocolVersion").GetString());
        Assert.Equal("JSONRPC", card.GetProperty("supportedInterfaces")[0].GetProperty("protocolBinding").GetString());
        Assert.Equal("http://localhost:5173/a2a/copilot-studio", card.GetProperty("supportedInterfaces")[0].GetProperty("url").GetString());
        Assert.False(card.GetProperty("capabilities").GetProperty("streaming").GetBoolean());
        Assert.Equal("text/plain", card.GetProperty("defaultOutputModes")[0].GetString());
        Assert.Equal("standard-harness-conversation", card.GetProperty("skills")[0].GetProperty("id").GetString());
        var auth = card.GetProperty("securitySchemes").GetProperty("entra").GetProperty("oauth2SecurityScheme");
        Assert.Equal($"https://login.microsoftonline.com/{BridgeFixture.Tenant}/oauth2/v2.0/token",
            auth.GetProperty("flows").GetProperty("authorizationCode").GetProperty("tokenUrl").GetString());
        Assert.Equal(BridgeFixture.Audience + "/Agent.Invoke",
            card.GetProperty("securityRequirements")[0].GetProperty("schemes").GetProperty("entra").GetProperty("list")[0].GetString());
        Assert.NotNull(response.Headers.CacheControl);
        Assert.Equal(0, _app.Backend.Starts);
    }

    [Theory]
    [InlineData("missing", 401)]
    [InlineData("scope", 403)]
    [InlineData("tenant", 403)]
    [InlineData("audience", 401)]
    [InlineData("issuer", 401)]
    [InlineData("expired", 401)]
    [InlineData("application", 403)]
    public async Task Invocation_requires_valid_delegated_identity(string scenario, int expected)
    {
        using var client = scenario == "missing" ? _app.CreateClient() : _app.AuthenticatedClient(
            scope: scenario is "scope" or "application" ? "" : "Agent.Invoke",
            audience: scenario == "audience" ? "api://another-api" : BridgeFixture.Audience,
            tenant: scenario == "tenant" ? BridgeFixture.OtherUser : BridgeFixture.Tenant,
            issuer: scenario == "issuer" ? "https://wrong.invalid" : "https://offline.invalid/tenant/v2.0",
            expired: scenario == "expired");
        using var response = await client.PostAsJsonAsync("/a2a/copilot-studio", Request());
        Assert.Equal(expected, (int)response.StatusCode);
        Assert.Empty(_app.Backend.Sent);
    }

    [Fact]
    public async Task Replies_exclude_greeting_and_preserve_all_answer_messages()
    {
        using var client = _app.AuthenticatedClient();
        var data = await SendAsync(client, Request("question"));
        Assert.Equal("Answer one\nAnswer two", data.GetProperty("result").GetProperty("message").GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal("ROLE_AGENT", data.GetProperty("result").GetProperty("message").GetProperty("role").GetString());
        Assert.Equal("question", Assert.Single(_app.Backend.Sent).Activity.Text);
    }

    [Fact]
    public async Task Context_is_reused_and_isolated_by_caller()
    {
        using var client = _app.AuthenticatedClient();
        var first = await SendAsync(client, Request());
        var context = first.GetProperty("result").GetProperty("message").GetProperty("contextId").GetString();
        var second = await SendAsync(client, Request("follow-up", context));
        Assert.Equal(context, second.GetProperty("result").GetProperty("message").GetProperty("contextId").GetString());
        Assert.Equal(1, _app.Backend.Starts);
        Assert.All(_app.Backend.Sent, sent => Assert.Equal("backend-1", sent.Conversation));
        using var other = _app.AuthenticatedClient(user: BridgeFixture.OtherUser);
        var denied = await SendAsync(other, Request("steal", context));
        Assert.Equal(-32602, denied.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(2, _app.Backend.Sent.Count);
    }

    [Fact]
    public async Task Unknown_and_expired_contexts_fail_without_silent_reset()
    {
        using var client = _app.AuthenticatedClient();
        var unknown = await SendAsync(client, Request(context: Guid.NewGuid().ToString("N")));
        Assert.Equal(-32602, unknown.GetProperty("error").GetProperty("code").GetInt32());
        var first = await SendAsync(client, Request());
        var context = first.GetProperty("result").GetProperty("message").GetProperty("contextId").GetString();
        _app.Clock.Advance(TimeSpan.FromMinutes(61));
        var expired = await SendAsync(client, Request(context: context));
        Assert.Equal(-32602, expired.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(1, _app.Backend.Starts);
    }

    [Fact]
    public async Task Backend_failures_are_protocol_errors_and_duplicate_ids_are_not_replayed()
    {
        _app.Backend.OnSend = (_, _, _) => throw new HttpRequestException("sensitive upstream response", null, HttpStatusCode.ServiceUnavailable);
        using var client = _app.AuthenticatedClient();
        var failure = await SendAsync(client, Request(id: "single-attempt"));
        Assert.Equal(-32603, failure.GetProperty("error").GetProperty("code").GetInt32());
        Assert.False(failure.TryGetProperty("result", out _));
        Assert.DoesNotContain("sensitive", failure.ToString());
        var replay = await SendAsync(client, Request(id: "single-attempt"));
        Assert.Equal(-32600, replay.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Single(_app.Backend.Sent);
    }

    [Fact]
    public async Task Timeout_includes_startup_and_stops_the_backend()
    {
        _app.Overrides["Limits:TimeoutSeconds"] = "1";
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _app.Backend.OnStart = async ct =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { cancelled.TrySetResult(); }
            return [];
        };
        using var client = _app.AuthenticatedClient();
        var failure = await SendAsync(client, Request());
        Assert.Equal(-32603, failure.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Contains("timed out", failure.GetProperty("error").GetProperty("message").GetString());
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Empty(_app.Backend.Sent);
    }

    [Fact]
    public async Task Same_context_cannot_execute_concurrent_turns()
    {
        using var client = _app.AuthenticatedClient();
        var initial = await SendAsync(client, Request());
        var context = initial.GetProperty("result").GetProperty("message").GetProperty("contextId").GetString();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _app.Backend.OnSend = async (_, _, ct) =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(ct);
            return [new Activity { Type = "message", Text = "continued" }];
        };
        var pending = SendAsync(client, Request(context: context));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var rejected = await SendAsync(client, Request(context: context));
        Assert.Equal(-32600, rejected.GetProperty("error").GetProperty("code").GetInt32());
        release.SetResult();
        Assert.True((await pending).TryGetProperty("result", out _));
        Assert.Equal(2, _app.Backend.Sent.Count);
    }

    [Theory]
    [InlineData("text", -32602)]
    [InlineData("data", -32005)]
    [InlineData("empty", -32602)]
    public async Task Invalid_inputs_never_reach_the_backend(string scenario, int expected)
    {
        _app.Overrides["Limits:MaxInputCharacters"] = "8";
        using var client = _app.AuthenticatedClient();
        object request = scenario == "data" ? new
        {
            jsonrpc = "2.0",
            id = "bad",
            method = "SendMessage",
            @params = new { message = new { role = "ROLE_USER", messageId = "bad-data", parts = new[] { new { data = new { value = 1 } } } } }
        } : Request(scenario == "text" ? "too much input" : "");
        var result = await SendAsync(client, request);
        Assert.Equal(expected, result.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(0, _app.Backend.Starts);
    }

    [Fact]
    public async Task Oversized_http_bodies_are_rejected_before_protocol_parsing()
    {
        _app.Overrides["Limits:MaxRequestBytes"] = "1024";
        using var client = _app.AuthenticatedClient();
        using var response = await client.PostAsync("/a2a/copilot-studio", new StringContent(new string('x', 1025), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(_app.Backend.Sent);
    }

    [Fact]
    public async Task Rate_limit_rejections_do_not_invoke_the_agent()
    {
        _app.Overrides["Limits:RequestsPerMinute"] = "1";
        using var client = _app.AuthenticatedClient();
        await SendAsync(client, Request());
        using var response = await client.PostAsJsonAsync("/a2a/copilot-studio", Request());
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Single(_app.Backend.Sent);
    }

    [Theory]
    [InlineData("message/send", -32601)]
    [InlineData("does-not-exist", -32601)]
    [InlineData("CreateTaskPushNotificationConfig", -32003)]
    public async Task Legacy_unknown_and_push_methods_return_explicit_errors(string method, int code)
    {
        using var client = _app.AuthenticatedClient();
        var data = await SendAsync(client, new { jsonrpc = "2.0", id = "invalid", method, @params = new { } });
        Assert.Equal(code, data.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Empty(_app.Backend.Sent);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("oversized")]
    [InlineData("attachment")]
    public async Task Empty_oversized_or_unsupported_responses_are_not_success(string scenario)
    {
        _app.Backend.OnSend = (_, _, _) => Task.FromResult<List<IActivity>>(scenario switch
        {
            "none" => [],
            "oversized" => [new Activity { Type = "message", Text = new string('x', 64001) }],
            _ => [new Activity { Type = "message", Text = "card", Attachments = [new Attachment { ContentType = "application/vnd.microsoft.card.adaptive", Content = new { } }] }]
        });
        using var client = _app.AuthenticatedClient();
        var result = await SendAsync(client, Request());
        Assert.Equal(-32006, result.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Health_and_discovery_do_not_sign_in_or_invoke_copilot()
    {
        using var client = _app.CreateClient();
        var live = await client.GetFromJsonAsync<JsonElement>("/health/live");
        var ready = await client.GetFromJsonAsync<JsonElement>("/health/ready");
        Assert.Equal("live", live.GetProperty("status").GetString());
        Assert.Equal("standard", ready.GetProperty("harness").GetString());
        Assert.Equal("single-instance-sqlite", ready.GetProperty("state").GetString());
        Assert.Equal(0, _app.Backend.Starts);
    }
}
