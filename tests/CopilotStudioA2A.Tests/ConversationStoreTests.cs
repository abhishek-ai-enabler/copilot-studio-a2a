using A2A;
using CopilotStudioA2A.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace CopilotStudioA2A.Tests;

public sealed class ConversationStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "standard-a2a-state-tests-" + Guid.NewGuid().ToString("N"));
    private readonly TestClock _clock = new();

    private ConversationStore Create(int maxConversations = 10, int maxReceipts = 100, string agent = "test_agent") =>
        new(new BridgeSettings
        {
            CopilotStudio = new CopilotSettings { SchemaName = agent, EnvironmentId = BridgeFixture.Tenant },
            State = new StateSettings { Directory = _directory, MaxConversations = maxConversations, MaxReceipts = maxReceipts }
        }, _clock, NullLogger<ConversationStore>.Instance);

    [Fact]
    public async Task Completed_conversation_and_duplicate_protection_survive_restart()
    {
        string context;
        using (var first = Create())
        {
            await first.StartAsync(default);
            var turn = await first.BeginAsync(null, "owner", "message-1", default);
            context = turn.ContextId;
            await first.SetConversationAsync(context, "backend-persisted", default);
            await first.EndAsync(context, true, default);
        }
        using var second = Create();
        await second.StartAsync(default);
        var resumed = await second.BeginAsync(context, "owner", "message-2", default);
        Assert.Equal("backend-persisted", resumed.ConversationId);
        await second.EndAsync(context, true, default);
        var duplicate = await Assert.ThrowsAsync<A2AException>(() => second.BeginAsync(context, "owner", "message-1", default));
        Assert.Equal(A2AErrorCode.InvalidRequest, duplicate.ErrorCode);
    }

    [Fact]
    public async Task Interrupted_work_is_invalidated_after_restart_but_cannot_be_replayed()
    {
        string context;
        using (var first = Create())
        {
            await first.StartAsync(default);
            var turn = await first.BeginAsync(null, "owner", "interrupted", default);
            context = turn.ContextId;
            await first.SetConversationAsync(context, "uncertain-backend", default);
        }
        using var second = Create();
        await second.StartAsync(default);
        var unknown = await Assert.ThrowsAsync<A2AException>(() => second.BeginAsync(context, "owner", "new-message", default));
        Assert.Equal(A2AErrorCode.InvalidParams, unknown.ErrorCode);
        var duplicate = await Assert.ThrowsAsync<A2AException>(() => second.BeginAsync(null, "owner", "interrupted", default));
        Assert.Equal(A2AErrorCode.InvalidRequest, duplicate.ErrorCode);
        var newTurn = await second.BeginAsync(null, "owner", "new-message", default);
        Assert.NotEqual(context, newTurn.ContextId);
        Assert.Null(newTurn.ConversationId);
    }

    [Fact]
    public async Task Expiry_reclaims_capacity_without_evicting_active_contexts()
    {
        using var store = Create(maxConversations: 1);
        await store.StartAsync(default);
        var active = await store.BeginAsync(null, "owner", "first", default);
        _clock.Advance(TimeSpan.FromMinutes(61));
        await Assert.ThrowsAsync<A2AException>(() => store.BeginAsync(null, "owner", "second", default));
        await store.EndAsync(active.ContextId, true, default);
        _clock.Advance(TimeSpan.FromMinutes(61));
        var next = await store.BeginAsync(null, "owner", "second", default);
        Assert.NotEqual(active.ContextId, next.ContextId);
    }

    [Fact]
    public async Task Receipt_limit_is_explicit_and_expiry_restores_capacity()
    {
        using var store = Create(maxReceipts: 1);
        await store.StartAsync(default);
        var first = await store.BeginAsync(null, "owner", "first", default);
        await store.EndAsync(first.ContextId, true, default);
        var full = await Assert.ThrowsAsync<A2AException>(() => store.BeginAsync(first.ContextId, "owner", "second", default));
        Assert.Contains("Receipt capacity", full.Message);
        _clock.Advance(TimeSpan.FromMinutes(62));
        var next = await store.BeginAsync(null, "owner", "second", default);
        Assert.NotEqual(first.ContextId, next.ContextId);
    }

    [Fact]
    public async Task Second_process_owner_cannot_open_the_same_state_directory()
    {
        using var first = Create();
        using var second = Create();
        await first.StartAsync(default);
        await Assert.ThrowsAsync<IOException>(() => second.StartAsync(default));
        await first.CheckAsync(default);
    }

    [Fact]
    public async Task Context_cannot_be_reused_for_a_different_agent()
    {
        string context;
        using (var first = Create())
        {
            await first.StartAsync(default);
            var turn = await first.BeginAsync(null, "owner", "first", default);
            context = turn.ContextId;
            await first.EndAsync(context, true, default);
        }
        using var changed = Create(agent: "another_agent");
        await changed.StartAsync(default);
        var failure = await Assert.ThrowsAsync<A2AException>(() => changed.BeginAsync(context, "owner", "second", default));
        Assert.Equal(A2AErrorCode.InvalidParams, failure.ErrorCode);
    }

    [Fact]
    public async Task Unknown_database_versions_fail_instead_of_overwriting_state()
    {
        using (var first = Create()) await first.StartAsync(default);
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(_directory, "conversations.db")};Pooling=False"))
        {
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version=999;";
            await command.ExecuteNonQueryAsync();
        }
        using var changed = Create();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => changed.StartAsync(default));
        Assert.Contains("Unsupported conversation database schema", failure.Message);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
