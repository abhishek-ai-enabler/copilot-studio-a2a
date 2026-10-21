using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Agents.CopilotStudio.Client;
using Microsoft.Agents.CopilotStudio.Client.Discovery;
using Microsoft.Agents.CopilotStudio.Client.Models;
using Microsoft.Agents.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Identity.Client;

namespace CopilotStudioA2A.Services;

public interface ICopilotTransport
{
    IAsyncEnumerable<IActivity> StartAsync(CancellationToken cancellationToken);
    IAsyncEnumerable<IActivity> SendAsync(string conversationId, IActivity activity, CancellationToken cancellationToken);
}

public interface ICopilotTransportFactory
{
    ICopilotTransport Create(CallerIdentity caller, CancellationToken cancellationToken);
}

public interface IDelegatedTokenProvider
{
    Task<string> GetAsync(string scope, CallerIdentity caller, CancellationToken cancellationToken);
}

public sealed class DelegatedTokenProvider : IDelegatedTokenProvider, IDisposable
{
    private readonly IConfidentialClientApplication _application;
    private readonly X509Certificate2? _certificate;

    public DelegatedTokenProvider(BridgeSettings settings)
    {
        var auth = settings.CopilotStudio.AzureAd;
        var builder = ConfidentialClientApplicationBuilder.Create(auth.ClientId)
            .WithAuthority(AzureCloudInstance.AzurePublic, auth.TenantId);
        if (!string.IsNullOrWhiteSpace(auth.CertificatePath))
        {
            _certificate = X509CertificateLoader.LoadPkcs12FromFile(auth.CertificatePath, auth.CertificatePassword,
                X509KeyStorageFlags.EphemeralKeySet);
            if (!_certificate.HasPrivateKey) throw new InvalidOperationException("OBO certificate must include a private key.");
            builder.WithCertificate(_certificate);
        }
        else builder.WithClientSecret(auth.ClientSecret);
        _application = builder.Build();
    }

    public async Task<string> GetAsync(string scope, CallerIdentity caller, CancellationToken cancellationToken)
    {
        var result = await _application.AcquireTokenOnBehalfOf([scope], new UserAssertion(caller.AccessToken))
            .ExecuteAsync(cancellationToken);
        return result.AccessToken;
    }

    public void Dispose() => _certificate?.Dispose();
}

public sealed class CopilotTransportFactory(
    BridgeSettings settings, IHttpClientFactory httpClients, IDelegatedTokenProvider tokens) : ICopilotTransportFactory
{
    public const string HttpClientName = "copilot-studio";

    public ICopilotTransport Create(CallerIdentity caller, CancellationToken cancellationToken)
    {
        var connection = new ConnectionSettings
        {
            EnvironmentId = settings.CopilotStudio.EnvironmentId,
            SchemaName = settings.CopilotStudio.SchemaName,
            DirectConnectUrl = string.IsNullOrEmpty(settings.CopilotStudio.ConnectionUrl) ? null : settings.CopilotStudio.ConnectionUrl,
            Cloud = PowerPlatformCloud.Prod,
            CopilotAgentType = AgentType.Published
        };
        var scope = CopilotClient.ScopeFromSettings(connection);
        var client = new CopilotClient(connection, httpClients,
            _ => tokens.GetAsync(scope, caller, cancellationToken),
            NullLogger.Instance, HttpClientName);
        return new SdkTransport(client);
    }

    private sealed class SdkTransport(CopilotClient client) : ICopilotTransport
    {
        public IAsyncEnumerable<IActivity> StartAsync(CancellationToken cancellationToken) =>
            client.StartConversationAsync(new StartRequest { EmitStartConversationEvent = true }, cancellationToken);

        public IAsyncEnumerable<IActivity> SendAsync(string conversationId, IActivity activity, CancellationToken cancellationToken) =>
            client.ExecuteAsync(conversationId, activity, cancellationToken);
    }
}

public sealed class CopilotResponseHandler(BridgeSettings settings, ILogger<CopilotResponseHandler> logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        try
        {
            if (!response.IsSuccessStatusCode)
            {
                var operation = request.Method == HttpMethod.Get ? "discovery"
                    : request.RequestUri?.AbsolutePath.EndsWith("/conversations", StringComparison.Ordinal) == true ? "startup" : "turn";
                var requestId = response.Headers.TryGetValues("x-ms-service-request-id", out var values) &&
                    Guid.TryParse(values.FirstOrDefault(), out var id) ? id.ToString() : "unavailable";
                var code = "unavailable";
                if (response.Content.Headers.ContentType?.MediaType == "application/json")
                {
                    await response.Content.LoadIntoBufferAsync(settings.Limits.MaxResponseBytes, cancellationToken);
                    try
                    {
                        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken),
                            cancellationToken: cancellationToken);
                        var error = body.RootElement;
                        if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("error", out var nested)) error = nested;
                        if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var value) &&
                            value.ValueKind == JsonValueKind.String && value.GetString() is { } text &&
                            Regex.IsMatch(text, @"^[A-Za-z0-9_.-]{1,100}$")) code = text;
                    }
                    catch (JsonException) { code = "invalid_json"; }
                }
                logger.LogWarning("Copilot Studio {Operation} failed: HTTP {Status}, code {Code}, request {RequestId}.",
                    operation, (int)response.StatusCode, code, requestId);
                throw new HttpRequestException($"Copilot Studio {operation} returned an unsuccessful HTTP response.", null, response.StatusCode);
            }
            // This adapter advertises non-streaming responses. Buffering caps the entire SSE payload before parsing.
            await response.Content.LoadIntoBufferAsync(settings.Limits.MaxResponseBytes, cancellationToken);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }
}
