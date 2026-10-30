namespace DispatchAi.Domain.Workflows;

/// <summary>
/// A problem in a workflow definition, located as precisely as possible so the author can find it.
/// </summary>
/// <param name="Source">The file, for example <c>hvac.v1.json</c>; empty when validating an in-memory definition.</param>
public sealed record DefinitionError(string Source, string? Trade, string? Category, string? Question, string Message)
{
    public override string ToString()
    {
        var location = string.Join(", ", new[]
        {
            Trade is null ? null : $"trade '{Trade}'",
            Category is null ? null : $"category '{Category}'",
            Question is null ? null : $"question '{Question}'",
        }.Where(part => part is not null));

        var prefix = string.IsNullOrEmpty(Source) ? "" : Source + ": ";
        return location.Length == 0 ? prefix + Message : $"{prefix}{location}: {Message}";
    }
}
