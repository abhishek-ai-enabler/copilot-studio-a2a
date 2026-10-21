using System.Diagnostics;
using System.Diagnostics.Metrics;
using A2A;
using Microsoft.Identity.Client;

namespace CopilotStudioA2A.Services;

public sealed class BridgeRequestHandler(
    BridgeSettings settings, IHttpContextAccessor contexts, IConversationStore store,
    ICopilotConversation copilot, ILogger<BridgeRequestHandler> logger) : IA2ARequestHandler
{
    public const string DiagnosticsName = "CopilotStudioA2A";
    private static readonly Meter Meter = new(DiagnosticsName);
    private static readonly Counter<long> Invocations = Meter.CreateCounter<long>("a2a.invocations");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("a2a.duration", "ms");
    private static readonly ActivitySource Activities = new(DiagnosticsName);

    public async Task<SendMessageResponse> SendMessageAsync(SendMessageRequest request, CancellationToken cancellationToken = default)
    {
        using var activity = Activities.StartActivity("copilot.invoke");
        var started = Stopwatch.GetTimestamp();
        var outcome = "failed";
        ConversationTurn? turn = null;
        var succeeded = false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.Limits.TimeoutSeconds));
        try
        {
            var message = request.Message;
            if (message is null || message.Role != Role.User || string.IsNullOrWhiteSpace(message.MessageId) ||
                message.MessageId.Length > 128 || message.Parts is not { Count: > 0 })
                throw new A2AException("A user message with a messageId (1-128 characters) and text parts is required.", A2AErrorCode.InvalidParams);
            if (message.ContextId is not null && !Guid.TryParseExact(message.ContextId, "N", out _))
                throw new A2AException("Use a contextId returned by this server.", A2AErrorCode.InvalidParams);
            if (message.TaskId is not null || message.ReferenceTaskIds?.Count > 0 || message.Extensions?.Count > 0)
                throw Unsupported();
            if (request.Configuration?.TaskPushNotificationConfig is not null) throw PushUnsupported();
            if (message.Parts.Any(p => p.Text is null || p.Data is not null || p.Raw is not null || p.Url is not null ||
                (p.MediaType is not null && p.MediaType != "text/plain")))
                throw new A2AException("Only text/plain parts are supported.", A2AErrorCode.ContentTypeNotSupported);
            var text = string.Join("\n", message.Parts.Select(p => p.Text));
            if (string.IsNullOrWhiteSpace(text) || text.Length > settings.Limits.MaxInputCharacters)
                throw new A2AException("Message is empty or exceeds the input limit.", A2AErrorCode.InvalidParams);
            if (request.Configuration?.AcceptedOutputModes is { Count: > 0 } modes &&
                !modes.Contains("text/plain", StringComparer.OrdinalIgnoreCase))
                throw new A2AException("Only text/plain output is supported.", A2AErrorCode.ContentTypeNotSupported);

            var caller = CallerIdentity.FromRequest(contexts.HttpContext ??
                throw new InvalidOperationException("An authenticated HTTP request is required."), settings.CopilotStudio.AzureAd);
            turn = await store.BeginAsync(message.ContextId, caller.OwnerKey, message.MessageId, deadline.Token);
            var answer = await copilot.ExecuteAsync(turn, caller, text,
                id => store.SetConversationAsync(turn.ContextId, id, deadline.Token), deadline.Token);
            await store.EndAsync(turn.ContextId, true, deadline.Token);
            succeeded = true;
            outcome = "succeeded";
            return new SendMessageResponse
            {
                Message = new Message
                {
                    Role = Role.Agent,
                    MessageId = Guid.NewGuid().ToString("N"),
                    ContextId = turn.ContextId,
                    Parts = [Part.FromText(answer)]
                }
            };
        }
        catch (A2AException ex)
        {
            logger.LogWarning("A2A invocation rejected with protocol code {Code}.", ex.ErrorCode);
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = "cancelled";
            logger.LogInformation("A2A caller cancelled the invocation; no automatic retry.");
            throw;
        }
        catch (OperationCanceledException)
        {
            outcome = "timeout";
            logger.LogWarning("A2A invocation exceeded its end-to-end deadline.");
            throw new A2AException("Copilot Studio invocation timed out; execution may have occurred. Do not automatically retry.", A2AErrorCode.InternalError);
        }
        catch (MsalException ex)
        {
            var code = ex.ErrorCode switch
            {
                "invalid_client" or "invalid_grant" or "interaction_required" or "consent_required" or
                "invalid_scope" or "unauthorized_client" => ex.ErrorCode,
                _ => "other"
            };
            var correlation = Guid.TryParse(ex.CorrelationId, out var id) ? id.ToString() : "unavailable";
            logger.LogWarning("Copilot Studio OBO token acquisition failed ({Code}, correlation {CorrelationId}). Provider details withheld.",
                code, correlation);
            var detail = code switch
            {
                "invalid_client" => "The bridge OBO credential was rejected. Check the configured client secret or certificate.",
                "invalid_scope" or "unauthorized_client" => "Check the bridge application's delegated Power Platform CopilotStudio.Copilots.Invoke permission and consent.",
                _ => "Delegated user sign-in or consent is required for Copilot Studio invocation."
            };
            throw new A2AException(detail + " Check service diagnostics; no automatic retry was performed.", A2AErrorCode.InvalidAgentResponse);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Copilot Studio transport failed with HTTP status {Status}; no automatic retry.", ex.StatusCode);
            throw new A2AException("Copilot Studio transport failed; execution may have occurred. No automatic retry was performed.", A2AErrorCode.InternalError);
        }
        catch (Exception ex)
        {
            logger.LogError("A2A invocation failed ({ErrorType}); sensitive details withheld.", ex.GetType().Name);
            throw new A2AException("The invocation failed. Check service diagnostics; do not automatically replay the request.", A2AErrorCode.InternalError);
        }
        finally
        {
            if (turn is not null && !succeeded)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await store.EndAsync(turn.ContextId, false, cleanup.Token); }
                catch (Exception ex)
                {
                    logger.LogCritical("Unable to invalidate uncertain conversation state ({ErrorType}). Restart recovery will remove in-flight contexts.", ex.GetType().Name);
                }
            }
            activity?.SetTag("outcome", outcome);
            if (!succeeded) activity?.SetStatus(ActivityStatusCode.Error);
            Invocations.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
            Duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, new KeyValuePair<string, object?>("outcome", outcome));
        }
    }

    private static A2AException Unsupported() => new("This is a synchronous, text-only agent. Tasks, streaming and extensions are not supported.", A2AErrorCode.UnsupportedOperation);
    private static A2AException PushUnsupported() => new("Push notifications are not supported.", A2AErrorCode.PushNotificationNotSupported);

    public IAsyncEnumerable<StreamResponse> SendStreamingMessageAsync(SendMessageRequest request, CancellationToken cancellationToken = default) => throw Unsupported();
    public Task<AgentTask> GetTaskAsync(GetTaskRequest request, CancellationToken cancellationToken = default) => throw Unsupported();
    public Task<ListTasksResponse> ListTasksAsync(ListTasksRequest request, CancellationToken cancellationToken = default) => throw Unsupported();
    public Task<AgentTask> CancelTaskAsync(CancelTaskRequest request, CancellationToken cancellationToken = default) => throw Unsupported();
    public IAsyncEnumerable<StreamResponse> SubscribeToTaskAsync(SubscribeToTaskRequest request, CancellationToken cancellationToken = default) => throw Unsupported();
    public Task<TaskPushNotificationConfig> CreateTaskPushNotificationConfigAsync(TaskPushNotificationConfig config, CancellationToken cancellationToken = default) => throw PushUnsupported();
    public Task<TaskPushNotificationConfig> GetTaskPushNotificationConfigAsync(GetTaskPushNotificationConfigRequest request, CancellationToken cancellationToken = default) => throw PushUnsupported();
    public Task<ListTaskPushNotificationConfigsResponse> ListTaskPushNotificationConfigsAsync(ListTaskPushNotificationConfigsRequest request, CancellationToken cancellationToken = default) => throw PushUnsupported();
    public Task DeleteTaskPushNotificationConfigAsync(DeleteTaskPushNotificationConfigRequest request, CancellationToken cancellationToken = default) => throw PushUnsupported();
    public Task<AgentCard> GetExtendedAgentCardAsync(GetExtendedAgentCardRequest request, CancellationToken cancellationToken = default) =>
        throw new A2AException("No authenticated extended card is configured.", A2AErrorCode.ExtendedAgentCardNotConfigured);
}
