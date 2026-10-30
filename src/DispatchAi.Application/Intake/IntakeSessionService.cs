using DispatchAi.Domain.Intake;

namespace DispatchAi.Application.Intake;

/// <param name="Version">Incremented on every save; a save only succeeds against the version it read.</param>
public sealed record StoredIntakeSession(IntakeState State, long Version);

/// <summary>The current tenant's intake sessions, one per conversation (AP12).</summary>
public interface IIntakeSessionStore
{
    Task<StoredIntakeSession?> GetAsync(string conversationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the state if the stored version still equals <paramref name="expectedVersion"/> (0: the session must not
    /// exist yet). Returns false, writing nothing, if another update got there first.
    /// </summary>
    Task<bool> TrySaveAsync(string conversationId, IntakeState state, long expectedVersion, CancellationToken cancellationToken = default);
}

/// <summary>Thrown when an update still conflicts after every retry. Nothing from this update was saved.</summary>
public sealed class IntakeSessionConflictException(string conversationId, int attempts)
    : Exception($"Intake session '{conversationId}' kept changing; the update was not saved after {attempts} attempts.");

/// <summary>
/// Applies intake updates with optimistic concurrency (trade-intake spec, "concurrent updates"). On a conflict the
/// update is re-applied to the freshly read state, so concurrent updates are merged and neither loses answers.
/// </summary>
public sealed class IntakeSessionService(IIntakeSessionStore store)
{
    /// <summary>Retries after the first attempt (design D7, AP12).</summary>
    public const int MaxRetries = 3;

    /// <param name="apply">
    /// Computes the new state from the current one, typically the intake engine. It must be pure: it can run more than
    /// once for one update, each time on newer state.
    /// </param>
    public async Task<(IntakeState State, TResult Result)> UpdateAsync<TResult>(
        string conversationId, Func<IntakeState, (IntakeState State, TResult Result)> apply, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        ArgumentNullException.ThrowIfNull(apply);

        for (var attempt = 1; attempt <= MaxRetries + 1; attempt++)
        {
            var current = await store.GetAsync(conversationId, cancellationToken);
            var (state, result) = apply(current?.State ?? IntakeState.Empty);

            if (await store.TrySaveAsync(conversationId, state, current?.Version ?? 0, cancellationToken))
            {
                return (state, result);
            }
        }

        throw new IntakeSessionConflictException(conversationId, MaxRetries + 1);
    }

    public async Task<IntakeState> GetAsync(string conversationId, CancellationToken cancellationToken = default) =>
        (await store.GetAsync(conversationId, cancellationToken))?.State ?? IntakeState.Empty;
}
