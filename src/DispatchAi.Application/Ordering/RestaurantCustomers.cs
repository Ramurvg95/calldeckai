namespace DispatchAi.Application.Ordering;

/// <summary>A restaurant's returning caller (call-quality): the name their last order was placed under.</summary>
public sealed record RestaurantCustomer(string Name, DateTimeOffset LastOrderUtc);

/// <summary>
/// The names returning callers ordered under, by the number they call from, per restaurant (call-quality). Only what
/// every order already holds (name and number); kept for a year after the last order.
/// </summary>
public interface IRestaurantCustomerStore
{
    Task<RestaurantCustomer?> GetAsync(string phoneE164, CancellationToken cancellationToken = default);

    Task RememberAsync(string phoneE164, string name, DateTimeOffset orderedAtUtc, CancellationToken cancellationToken = default);
}

public static class RestaurantCustomerName
{
    public const int MaxLength = 40;

    /// <summary>
    /// The name as the assistant may say it: letters, spaces, apostrophes, hyphens and dots only, at most
    /// <see cref="MaxLength"/> characters; null when nothing is left. It came from a caller, so it is never an instruction.
    /// </summary>
    public static string? Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var kept = new string([.. name.Where(c => char.IsLetter(c) || c is ' ' or '\'' or '-' or '.')]);
        var oneLine = string.Join(' ', kept.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return oneLine.Length == 0 ? null : oneLine[..Math.Min(oneLine.Length, MaxLength)].Trim();
    }
}
