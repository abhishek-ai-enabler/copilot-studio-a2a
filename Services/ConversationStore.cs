using A2A;
using Microsoft.Data.Sqlite;

namespace CopilotStudioA2A.Services;

public sealed record ConversationTurn(string ContextId, string? ConversationId);

public interface IConversationStore
{
    Task<ConversationTurn> BeginAsync(string? contextId, string owner, string messageId, CancellationToken cancellationToken);
    Task SetConversationAsync(string contextId, string conversationId, CancellationToken cancellationToken);
    Task EndAsync(string contextId, bool succeeded, CancellationToken cancellationToken);
    Task CheckAsync(CancellationToken cancellationToken);
}

public sealed class ConversationStore(BridgeSettings settings, TimeProvider clock, ILogger<ConversationStore> logger)
    : IConversationStore, IHostedService, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SqliteConnection? _connection;
    private FileStream? _instanceLock;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var directory = Path.GetFullPath(settings.State.Directory);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else
        {
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if ((File.GetUnixFileMode(directory) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
                throw new InvalidOperationException("State directory must be private to the service account (Unix mode 0700).");
        }
        _instanceLock = new FileStream(Path.Combine(directory, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "conversations.db"),
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        await _connection.OpenAsync(cancellationToken);
        using var version = _connection.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        var schemaVersion = Convert.ToInt32(await version.ExecuteScalarAsync(cancellationToken));
        if (schemaVersion is not (0 or 1)) throw new InvalidOperationException("Unsupported conversation database schema version.");
        using var command = _connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=FULL;
            CREATE TABLE IF NOT EXISTS conversations (
                context_id TEXT PRIMARY KEY, owner TEXT NOT NULL, target TEXT NOT NULL,
                conversation_id TEXT, expires INTEGER NOT NULL, busy INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS receipts (
                owner TEXT NOT NULL, target TEXT NOT NULL, message_id TEXT NOT NULL, expires INTEGER NOT NULL,
                PRIMARY KEY (owner, target, message_id));
            CREATE INDEX IF NOT EXISTS conversation_expiry ON conversations(expires);
            CREATE INDEX IF NOT EXISTS receipt_expiry ON receipts(expires);
            PRAGMA user_version=1;
            DELETE FROM conversations WHERE busy=1;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
        logger.LogInformation("SQLite conversation store ready; single-instance ownership acquired.");
    }

    public async Task<ConversationTurn> BeginAsync(string? contextId, string owner, string messageId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var connection = Connection;
            using var transaction = connection.BeginTransaction();
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            var expires = now + settings.State.IdleMinutes * 60L;
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM conversations WHERE expires <= $now AND busy=0; DELETE FROM receipts WHERE expires <= $now;";
            command.Parameters.AddWithValue("$now", now);
            await command.ExecuteNonQueryAsync(cancellationToken);
            command.Parameters.Clear();
            command.CommandText = "SELECT COUNT(*) FROM receipts WHERE owner=$owner AND target=$target AND message_id=$message;";
            command.Parameters.AddWithValue("$owner", owner);
            command.Parameters.AddWithValue("$target", settings.TargetKey);
            command.Parameters.AddWithValue("$message", messageId);
            if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) != 0)
                throw new A2AException("This messageId has already been submitted. Do not replay an uncertain invocation.", A2AErrorCode.InvalidRequest);
            command.CommandText = "SELECT COUNT(*) FROM receipts;";
            if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) >= settings.State.MaxReceipts)
                throw new A2AException("Receipt capacity reached; retry only after expiry without resubmitting accepted work.", A2AErrorCode.InternalError);

            string? conversationId = null;
            if (contextId is not null)
            {
                command.CommandText = "SELECT conversation_id, busy FROM conversations WHERE context_id=$context AND owner=$owner AND target=$target AND expires > $now;";
                command.Parameters.AddWithValue("$context", contextId);
                command.Parameters.AddWithValue("$now", now);
                using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    throw new A2AException("Context is unavailable, expired or not owned by this caller. Start a new context.", A2AErrorCode.InvalidParams);
                if (reader.GetInt64(1) != 0)
                    throw new A2AException("A turn is already in progress for this context.", A2AErrorCode.InvalidRequest);
                conversationId = reader.IsDBNull(0) ? null : reader.GetString(0);
            }
            else
            {
                command.CommandText = "SELECT COUNT(*) FROM conversations;";
                if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) >= settings.State.MaxConversations)
                    throw new A2AException("Conversation capacity reached; wait for idle contexts to expire.", A2AErrorCode.InternalError);
                contextId = Guid.NewGuid().ToString("N");
                command.Parameters.AddWithValue("$context", contextId);
                command.Parameters.AddWithValue("$expires", expires);
                command.CommandText = "INSERT INTO conversations VALUES ($context,$owner,$target,NULL,$expires,0);";
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            if (!command.Parameters.Contains("$expires")) command.Parameters.AddWithValue("$expires", expires);
            command.CommandText = """
                UPDATE conversations SET busy=1, expires=$expires WHERE context_id=$context;
                INSERT INTO receipts VALUES ($owner,$target,$message,$receiptExpires);
                """;
            command.Parameters.AddWithValue("$receiptExpires", expires + settings.Limits.TimeoutSeconds);
            await command.ExecuteNonQueryAsync(cancellationToken);
            transaction.Commit();
            return new ConversationTurn(contextId, conversationId);
        }
        finally { _gate.Release(); }
    }

    public async Task SetConversationAsync(string contextId, string conversationId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "UPDATE conversations SET conversation_id=$conversation WHERE context_id=$context AND busy=1;";
            command.Parameters.AddWithValue("$conversation", conversationId);
            command.Parameters.AddWithValue("$context", contextId);
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new InvalidOperationException("Active conversation state is unavailable.");
        }
        finally { _gate.Release(); }
    }

    public async Task EndAsync(string contextId, bool succeeded, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var command = Connection.CreateCommand();
            command.CommandText = succeeded
                ? "UPDATE conversations SET busy=0, expires=$expires WHERE context_id=$context;"
                : "DELETE FROM conversations WHERE context_id=$context;";
            command.Parameters.AddWithValue("$context", contextId);
            command.Parameters.AddWithValue("$expires", clock.GetUtcNow().ToUnixTimeSeconds() + settings.State.IdleMinutes * 60L);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM conversations;";
            await command.ExecuteScalarAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    private SqliteConnection Connection => _connection ?? throw new InvalidOperationException("Conversation store is not initialized.");
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public void Dispose()
    {
        _connection?.Dispose();
        _instanceLock?.Dispose();
        _gate.Dispose();
    }
}
