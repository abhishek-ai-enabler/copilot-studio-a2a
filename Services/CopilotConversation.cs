using System.Text.Json;
using A2A;
using Microsoft.Agents.Core.Models;
using Activity = Microsoft.Agents.Core.Models.Activity;

namespace CopilotStudioA2A.Services;

public interface ICopilotConversation
{
    Task<string> ExecuteAsync(ConversationTurn turn, CallerIdentity caller, string text,
        Func<string, Task> saveConversation, CancellationToken cancellationToken);
}

public sealed class CopilotConversation(BridgeSettings settings, ICopilotTransportFactory factory) : ICopilotConversation
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<string> ExecuteAsync(ConversationTurn turn, CallerIdentity caller, string text,
        Func<string, Task> saveConversation, CancellationToken cancellationToken)
    {
        var transport = factory.Create(caller, cancellationToken);
        var budget = new ActivityBudget(settings.Limits);
        var conversationId = turn.ConversationId;
        var exchanged = false;
        if (conversationId is null)
        {
            var startup = await ReadAsync(transport.StartAsync(cancellationToken), budget, cancellationToken);
            var ids = startup.Select(a => a.Conversation?.Id).Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal).ToArray();
            if (ids.Length != 1 || ids[0]!.Length > 512)
                throw InvalidResponse("Copilot Studio did not return one valid conversation ID.");
            conversationId = ids[0]!;
            await saveConversation(conversationId);
            if (FindChallenge(startup) is { } startupChallenge)
            {
                await ExchangeAsync(transport, conversationId, startupChallenge, caller, budget, cancellationToken);
                exchanged = true;
            }
        }

        var replies = await ReadAsync(transport.SendAsync(conversationId,
            new Activity { Type = "message", Text = text }, cancellationToken), budget, cancellationToken);
        if (FindChallenge(replies) is { } challenge)
        {
            if (exchanged) throw AuthenticationRequired();
            replies = await ExchangeAsync(transport, conversationId, challenge, caller, budget, cancellationToken);
        }
        var texts = new List<string>();
        foreach (var activity in replies.Where(a => a.Type == "message" && a.From?.Role != "user"))
        {
            if (!string.IsNullOrWhiteSpace(activity.Text)) texts.Add(activity.Text);
            foreach (var attachment in activity.Attachments ?? [])
            {
                if (!settings.CopilotStudio.RenderAdaptiveCardText || attachment.ContentType != AdaptiveCardText.ContentType)
                    throw InvalidResponse("The agent returned rich content; this adapter supports text-only responses.");
                texts.Add(AdaptiveCardText.Render(attachment.Content, settings.Limits.MaxOutputCharacters));
            }
        }
        if (texts.Count == 0)
            throw InvalidResponse("Copilot Studio returned no text response. The turn was not replayed.");
        var answer = string.Join("\n", texts);
        if (answer.Length > settings.Limits.MaxOutputCharacters)
            throw InvalidResponse("Copilot Studio response exceeds the output limit.");
        return answer;
    }

    private async Task<List<IActivity>> ExchangeAsync(ICopilotTransport transport, string conversationId, OAuthCard card,
        CallerIdentity caller, ActivityBudget budget, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(settings.CopilotStudio.SsoConnectionName) ||
            card.ConnectionName != settings.CopilotStudio.SsoConnectionName ||
            card.TokenExchangeResource?.Uri != settings.CopilotStudio.AzureAd.Audience ||
            string.IsNullOrWhiteSpace(card.TokenExchangeResource?.Id))
            throw AuthenticationRequired();

        var replies = await ReadAsync(transport.SendAsync(conversationId, new Activity
        {
            Type = "invoke",
            Name = "signin/tokenExchange",
            Value = new TokenExchangeInvokeRequest
            {
                ConnectionName = card.ConnectionName,
                Id = card.TokenExchangeResource.Id,
                Token = caller.AccessToken
            }
        }, cancellationToken), budget, cancellationToken);

        var acknowledgements = replies.Where(a => a.Type == "invokeResponse")
            .Select(a => JsonSerializer.SerializeToElement(a.Value).Deserialize<InvokeResponse>(JsonOptions)).ToArray();
        if (acknowledgements.Length == 0 || acknowledgements.Any(a => a?.Status != 200) || FindChallenge(replies) is not null)
            throw AuthenticationRequired();
        return replies;
    }

    private static OAuthCard? FindChallenge(IEnumerable<IActivity> activities)
    {
        var cards = activities.SelectMany(a => a.Attachments ?? [])
            .Where(a => a.ContentType == OAuthCard.ContentType)
            .Select(a => JsonSerializer.SerializeToElement(a.Content).Deserialize<OAuthCard>(JsonOptions)).ToArray();
        if (cards.Length > 1 || cards.Any(c => c is null)) throw AuthenticationRequired();
        return cards.SingleOrDefault();
    }

    private static async Task<List<IActivity>> ReadAsync(IAsyncEnumerable<IActivity> source, ActivityBudget budget,
        CancellationToken cancellationToken)
    {
        var activities = new List<IActivity>();
        await foreach (var activity in source.WithCancellation(cancellationToken))
        {
            budget.Add(activity);
            if (activity.Type == "event" && activity.Name == "error")
                throw InvalidResponse("Copilot Studio reported an execution error.");
            activities.Add(activity);
        }
        return activities;
    }

    private static A2AException AuthenticationRequired() => new(
        "Agent sign-in is required or its SSO exchange was not confirmed. Configure the approved SSO connection and resource; no automatic retry was performed.",
        A2AErrorCode.InvalidAgentResponse);

    private static A2AException InvalidResponse(string message) => new(message, A2AErrorCode.InvalidAgentResponse);

    private sealed class ActivityBudget(LimitSettings limits)
    {
        private int _count;
        private long _characters;
        public void Add(IActivity activity)
        {
            _characters += activity.Text?.Length ?? 0;
            if (++_count > limits.MaxActivities || _characters > limits.MaxOutputCharacters)
                throw InvalidResponse("Copilot Studio response exceeds the activity or text limit.");
        }
    }
}
