using System.Text.Json;
using Microsoft.Agents.Core.Models;
using Activity = Microsoft.Agents.Core.Models.Activity;

namespace CopilotStudioA2A.Tests;

public sealed class AdaptiveCardTests : IAsyncLifetime
{
    private readonly BridgeFixture _app = new();
    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => _app.CleanAsync();

    private void RespondWith(string card, bool enabled = true)
    {
        _app.Overrides["CopilotStudio:RenderAdaptiveCardText"] = enabled.ToString();
        _app.Backend.OnSend = (_, _, _) => Task.FromResult<List<IActivity>>(
            [new Activity
            {
                Type = "message",
                Attachments = [new Attachment
                {
                    ContentType = "application/vnd.microsoft.card.adaptive",
                    Content = JsonSerializer.Deserialize<JsonElement>(card)
                }]
            }]);
    }

    [Fact]
    public async Task Presentation_text_is_returned_in_card_order_without_hidden_text()
    {
        RespondWith("""
            {"type":"AdaptiveCard","version":"1.5","body":[
              {"type":"TextBlock","text":"Heading"},
              {"type":"Container","items":[{"type":"TextBlock","text":"Detail"}]},
              {"type":"ColumnSet","columns":[
                {"type":"Column","items":[{"type":"TextBlock","text":"Left"}]},
                {"type":"Column","items":[{"type":"TextBlock","text":"Right"}]}]},
              {"type":"TextBlock","text":"hidden","isVisible":false}]}
            """);
        using var client = _app.AuthenticatedClient();
        var response = await ProtocolTests.SendAsync(client, ProtocolTests.Request());
        Assert.Equal("Heading\nDetail\nLeft\nRight", response.GetProperty("result").GetProperty("message")
            .GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Single(_app.Backend.Sent);
    }

    [Theory]
    [InlineData("""{"actions":[{"type":"Action.OpenUrl","url":"https://offline.invalid/signin"}]}""")]
    [InlineData("""{"body":[{"type":"ActionSet","actions":[{"type":"Action.Submit"}]}]}""")]
    [InlineData("""{"body":[{"type":"Input.Text","id":"approval"}]}""")]
    [InlineData("""{"body":[{"type":"TextBlock","text":"Connect","selectAction":{"type":"Action.OpenUrlDialog"}}]}""")]
    [InlineData("""{"authentication":{"text":"Sign in"}}""")]
    [InlineData("""{"refresh":{"action":{"type":"Action.Execute","verb":"approve"}}}""")]
    [InlineData("""{"body":[{"type":"ColumnSet","columns":[{"type":"Column","items":[{"type":"Image","url":"https://offline.invalid/icon"}]}]},{"type":"TextBlock","text":"Connect"},{"type":"ActionSet","actions":[{"type":"Action.OpenUrlDialog"},{"type":"Action.Submit"}]}]}""")]
    public async Task Interactive_cards_are_explicit_failures_and_never_submitted(string properties)
    {
        RespondWith("""{"type":"AdaptiveCard","version":"1.5",""" + properties[1..]);
        using var client = _app.AuthenticatedClient();
        var response = await ProtocolTests.SendAsync(client, ProtocolTests.Request());
        Assert.Equal(-32006, response.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Contains("interactive", response.GetProperty("error").GetProperty("message").GetString());
        Assert.DoesNotContain("offline.invalid", response.ToString());
        Assert.False(response.TryGetProperty("result", out _));
        Assert.Single(_app.Backend.Sent);
        Assert.All(_app.Backend.Sent, sent => Assert.Equal("message", sent.Activity.Type));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"type":1,"version":"1.5","body":[]}""")]
    [InlineData("""{"type":"AdaptiveCard","version":"1.5","body":[{"type":"Image","url":"https://offline.invalid/image"}]}""")]
    [InlineData("""{"type":"AdaptiveCard","version":"1.5","body":[{"type":"TextBlock","text":123}]}""")]
    [InlineData("""{"type":"AdaptiveCard","version":"1.5","body":[{"type":"TextBlock","text":"hidden","isVisible":false}]}""")]
    [InlineData("""{"type":"AdaptiveCard","version":"1.5","body":[{"type":"TextBlock","text":"answer","requires":{"unknown":"1.0"}}]}""")]
    public async Task Unsupported_or_empty_cards_are_not_silently_dropped(string card)
    {
        RespondWith(card);
        using var client = _app.AuthenticatedClient();
        var response = await ProtocolTests.SendAsync(client, ProtocolTests.Request());
        Assert.Equal(-32006, response.GetProperty("error").GetProperty("code").GetInt32());
        Assert.False(response.TryGetProperty("result", out _));
    }

    [Theory]
    [InlineData(8, true)]
    [InlineData(9, false)]
    public async Task Rendered_card_text_obeys_exact_output_limit(int length, bool succeeds)
    {
        _app.Overrides["Limits:MaxOutputCharacters"] = "8";
        _app.Backend.OnStart = _ => Task.FromResult<List<IActivity>>(
            [new Activity { Type = "event", Conversation = new ConversationAccount { Id = "card-test" } }]);
        RespondWith(JsonSerializer.Serialize(new
        {
            type = "AdaptiveCard", version = "1.5", body = new[] { new { type = "TextBlock", text = new string('x', length) } }
        }));
        using var client = _app.AuthenticatedClient();
        var response = await ProtocolTests.SendAsync(client, ProtocolTests.Request());
        if (succeeds)
            Assert.Equal("xxxxxxxx", response.GetProperty("result").GetProperty("message").GetProperty("parts")[0].GetProperty("text").GetString());
        else
            Assert.Equal(-32006, response.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Rendering_remains_opt_in()
    {
        RespondWith("""{"type":"AdaptiveCard","version":"1.5","body":[{"type":"TextBlock","text":"answer"}]}""", enabled: false);
        using var client = _app.AuthenticatedClient();
        var response = await ProtocolTests.SendAsync(client, ProtocolTests.Request());
        Assert.Equal(-32006, response.GetProperty("error").GetProperty("code").GetInt32());
        Assert.False(response.TryGetProperty("result", out _));
    }
}
