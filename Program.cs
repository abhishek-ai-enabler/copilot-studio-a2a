using System.Security.Claims;
using System.Threading.RateLimiting;
using A2A;
using A2A.AspNetCore;
using CopilotStudioA2A.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Data.Sqlite;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(sp =>
{
    var configuration = sp.GetRequiredService<IConfiguration>();
    foreach (var key in new[] { "ConnectionMode", "EnableAuthPassthrough", "Cloud", "DirectConnectUrl", "DirectLineSecret", "TokenEndpoint" })
    {
        if (!string.IsNullOrWhiteSpace(configuration[$"CopilotStudio:{key}"]))
            throw new InvalidOperationException($"Remove obsolete CopilotStudio:{key}; this adapter is SDK-only, delegated and commercial-cloud only.");
    }
    var settings = configuration.Get<BridgeSettings>() ?? new BridgeSettings();
    settings.Validate(sp.GetRequiredService<IHostEnvironment>().IsDevelopment());
    return settings;
});
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<ConversationStore>();
builder.Services.AddSingleton<IConversationStore>(sp => sp.GetRequiredService<ConversationStore>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<ConversationStore>());
builder.Services.AddSingleton<IDelegatedTokenProvider, DelegatedTokenProvider>();
builder.Services.AddSingleton<ICopilotTransportFactory, CopilotTransportFactory>();
builder.Services.AddSingleton<ICopilotConversation, CopilotConversation>();
builder.Services.AddSingleton<IA2ARequestHandler, BridgeRequestHandler>();
builder.Services.AddTransient<CopilotResponseHandler>();
builder.Services.AddHttpClient(CopilotTransportFactory.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    .AddHttpMessageHandler<CopilotResponseHandler>()
    .RemoveAllLoggers();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).Configure<BridgeSettings>((options, settings) =>
{
    var auth = settings.CopilotStudio.AzureAd;
    options.Authority = auth.Authority;
    options.MapInboundClaims = false;
    options.IncludeErrorDetails = false;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        RequireSignedTokens = true,
        ValidAudiences = [Guid.Parse(auth.ClientId).ToString(), auth.Audience],
        ClockSkew = TimeSpan.FromMinutes(1)
    };
});
builder.Services.AddAuthorization();
builder.Services.AddOptions<AuthorizationOptions>().Configure<BridgeSettings>((options, settings) =>
    options.AddPolicy("A2A", policy => policy.RequireAuthenticatedUser()
        .RequireAssertion(context => CallerIdentity.IsAuthorized(context.User, settings.CopilotStudio.AzureAd))));
builder.Services.AddRateLimiter(_ => { });
builder.Services.AddOptions<RateLimiterOptions>().Configure<BridgeSettings>((options, settings) =>
{
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
        RateLimitPartition.GetConcurrencyLimiter("invocations", _ => new ConcurrencyLimiterOptions
        {
            PermitLimit = settings.Limits.ConcurrentRequests,
            QueueLimit = 0
        }));
    options.AddPolicy("per-user", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirstValue("oid") ?? "unauthenticated",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = settings.Limits.RequestsPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    options.OnRejected = async (context, cancellationToken) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
            context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(retry.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await TypedResults.Problem(statusCode: 429, title: "Invocation capacity exceeded",
            detail: "This request was not dispatched to Copilot Studio.").ExecuteAsync(context.HttpContext);
    };
});
builder.Services.AddOptions<KestrelServerOptions>().Configure<BridgeSettings>((options, settings) =>
    options.Limits.MaxRequestBodySize = settings.Limits.MaxRequestBytes);

var app = builder.Build();
var settings = app.Services.GetRequiredService<BridgeSettings>();
app.UseExceptionHandler();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.Use(async (context, next) =>
{
    if (context.Request.Path == AgentCardFactory.Endpoint && HttpMethods.IsPost(context.Request.Method))
    {
        var maximum = settings.Limits.MaxRequestBytes;
        if (context.Request.ContentLength > maximum)
        {
            await TypedResults.Problem(statusCode: 413, title: "A2A request exceeds the byte limit").ExecuteAsync(context);
            return;
        }
        var original = context.Request.Body;
        using var body = new MemoryStream();
        var buffer = new byte[Math.Min(maximum + 1, 8192)];
        using var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        readDeadline.CancelAfter(TimeSpan.FromSeconds(settings.Limits.TimeoutSeconds));
        try
        {
            int count;
            while ((count = await original.ReadAsync(buffer, readDeadline.Token)) != 0)
            {
                if (body.Length + count > maximum)
                {
                    await TypedResults.Problem(statusCode: 413, title: "A2A request exceeds the byte limit").ExecuteAsync(context);
                    return;
                }
                body.Write(buffer, 0, count);
            }
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            await TypedResults.Problem(statusCode: 408, title: "A2A request body timed out").ExecuteAsync(context);
            return;
        }
        body.Position = 0;
        context.Request.Body = body;
        try { await next(context); }
        finally { context.Request.Body = original; }
    }
    else await next(context);
});

var card = AgentCardFactory.Create(settings);
app.MapWellKnownAgentCard(card).DisableRateLimiting();
app.MapGroup(AgentCardFactory.Endpoint).MapWellKnownAgentCard(card).DisableRateLimiting();
app.MapA2A(app.Services.GetRequiredService<IA2ARequestHandler>(), AgentCardFactory.Endpoint)
    .RequireAuthorization("A2A").RequireRateLimiting("per-user");
app.MapGet("/health/live", () => TypedResults.Ok(new { status = "live" })).DisableRateLimiting();
app.MapGet("/health/ready", async (IConversationStore store, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    deadline.CancelAfter(TimeSpan.FromSeconds(5));
    try
    {
        await store.CheckAsync(deadline.Token);
        return Results.Ok(new { status = "ready", harness = "standard", protocol = "1.0", state = "single-instance-sqlite" });
    }
    catch (Exception ex) when (ex is SqliteException or InvalidOperationException or OperationCanceledException)
    {
        logger.LogError("Conversation store readiness failed ({ErrorType}).", ex.GetType().Name);
        return Results.Problem(statusCode: 503, title: "Conversation store unavailable");
    }
}).DisableRateLimiting();
app.Run();

public partial class Program;
