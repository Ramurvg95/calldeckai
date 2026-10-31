namespace DispatchAi.Application.Telephony;

/// <summary>A tool call's stored outcome (AP13): exactly one of a result or an error, as returned the first time.</summary>
/// <param name="IsError">True if <paramref name="Text"/> was returned as the tool's error.</param>
public sealed record StoredToolOutcome(bool IsError, string Text);

/// <summary>What is stored for a tool-call id: nothing, a claim still running, or the finished outcome.</summary>
public abstract record ToolCallRecord;

/// <summary>Another delivery of the same tool call is running it now.</summary>
public sealed record ToolCallRunning : ToolCallRecord;

public sealed record ToolCallFinished(StoredToolOutcome Outcome) : ToolCallRecord;

/// <summary>
/// The current tenant's tool-call outcomes (AP13), so a state-changing tool takes effect at most once per tool-call id
/// (voice-agent-integration spec, "Tool calls are idempotent per tool-call identifier"). Entries expire after 30 days.
/// </summary>
public interface IToolResultStore
{
    Task<ToolCallRecord?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Claims the key for running the tool. False if any delivery claimed it first; nothing was written.</summary>
    Task<bool> TryClaimAsync(string key, string tool, CancellationToken cancellationToken = default);

    /// <summary>Stores the outcome of a claimed key; later deliveries get it back.</summary>
    Task CompleteAsync(string key, StoredToolOutcome outcome, CancellationToken cancellationToken = default);

    /// <summary>Drops a claim whose tool failed before producing an outcome, so a retry can run it.</summary>
    Task ReleaseAsync(string key, CancellationToken cancellationToken = default);
}
