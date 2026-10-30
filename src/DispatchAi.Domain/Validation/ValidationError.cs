namespace DispatchAi.Domain.Validation;

/// <param name="Field">The offending field, for example <c>timeZone</c> or <c>hours[2]</c>.</param>
public sealed record ValidationError(string Field, string Message);

/// <summary>Thrown when input fails validation; nothing was stored.</summary>
public sealed class ValidationFailedException(IReadOnlyList<ValidationError> errors)
    : Exception("Validation failed: " + string.Join("; ", errors.Select(e => $"{e.Field}: {e.Message}")))
{
    public IReadOnlyList<ValidationError> Errors { get; } = errors;
}
