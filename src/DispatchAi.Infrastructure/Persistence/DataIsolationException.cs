namespace DispatchAi.Infrastructure.Persistence;

/// <summary>
/// A storage request was blocked because it would touch data outside the allowed scope (another tenant's items,
/// or tenant items through the platform table). This is always a programming error, never a user error.
/// </summary>
public sealed class DataIsolationException(string message) : InvalidOperationException(message);
