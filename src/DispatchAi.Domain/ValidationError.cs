namespace DispatchAi.Domain;

/// <summary>One problem with submitted data, naming the field so callers can show it next to the right input.</summary>
public sealed record ValidationError(string Field, string Message);
