using System.Text.Json;
using System.Text.RegularExpressions;

namespace DispatchAi.Infra;

/// <summary>
/// The domain's other DNS records, carried into Route 53 when the domain's name servers move there (company-website D6):
/// the mailbox (MX, SPF, DKIM, DMARC, mail-app setup) and the certificate's validation records, which ACM needs again at
/// each renewal. Public values only. The website's own records (the domain and www) are made by the stack.
/// </summary>
public sealed record SiteDns(IReadOnlyList<SiteDns.Mx> MailServers, IReadOnlyList<SiteDns.Txt> Texts, IReadOnlyList<SiteDns.Cname> Aliases)
{
    public sealed record Mx(int Priority, string Host);

    /// <summary>A TXT record set; <paramref name="Name"/> is relative to the domain, "" for the domain itself.</summary>
    public sealed record Txt(string Name, IReadOnlyList<string> Values);

    /// <summary>A CNAME; <paramref name="Name"/> is relative to the domain.</summary>
    public sealed record Cname(string Name, string Target);

    public static readonly SiteDns None = new([], [], []);

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip };

    private static readonly Regex Label = new(@"^(?:[a-z0-9_](?:[a-z0-9_-]{0,61}[a-z0-9])?)(?:\.[a-z0-9_](?:[a-z0-9_-]{0,61}[a-z0-9])?)*$", RegexOptions.CultureInvariant);

    private static readonly Regex Host = new(@"^[a-z0-9_](?:[a-z0-9_-]{0,61}[a-z0-9])?(?:\.[a-z0-9_](?:[a-z0-9_-]{0,61}[a-z0-9])?)+$", RegexOptions.CultureInvariant);

    /// <summary>Reads and checks the records file; a mistake stops the deploy before anything changes in AWS.</summary>
    public static SiteDns Load(string path)
    {
        var file = JsonSerializer.Deserialize<SiteDns>(File.ReadAllText(path), Json)
            ?? throw new ArgumentException($"{path} is empty");
        var dns = new SiteDns(
            [.. (file.MailServers ?? []).Select(m => m with { Host = Normalize(m.Host) })],
            [.. (file.Texts ?? []).Select(t => t with { Name = Normalize(t.Name) })],
            [.. (file.Aliases ?? []).Select(c => c with { Name = Normalize(c.Name), Target = Normalize(c.Target) })]);
        dns.Check(path);
        return dns;
    }

    private static string Normalize(string? value) => (value ?? "").Trim().TrimEnd('.').ToLowerInvariant();

    private void Check(string path)
    {
        void Fail(string message) => throw new ArgumentException($"{path}: {message}");

        foreach (var mx in MailServers)
        {
            if (mx.Priority is < 0 or > 65535 || !Host.IsMatch(mx.Host))
            {
                Fail($"mail server \"{mx.Host}\" (priority {mx.Priority}) is not a host name with a priority 0-65535");
            }
        }

        foreach (var txt in Texts)
        {
            if ((txt.Name != "" && !Label.IsMatch(txt.Name)) || txt.Values is null || txt.Values.Count == 0 || txt.Values.Any(v => string.IsNullOrEmpty(v) || v.Length > 255))
            {
                Fail($"text record \"{txt.Name}\" needs a valid name and 1+ values of 1-255 characters");
            }
        }

        if (Texts.GroupBy(t => t.Name).Any(g => g.Count() > 1))
        {
            Fail("each text record name may appear once (put several values in one record)");
        }

        foreach (var alias in Aliases)
        {
            // The domain and www point at the website (made by the stack); a CNAME at the domain itself is not allowed.
            if (alias.Name is "" or "www" || !Label.IsMatch(alias.Name) || !Host.IsMatch(alias.Target))
            {
                Fail($"alias \"{alias.Name}\" -> \"{alias.Target}\": the name must be a subdomain other than www, the target a host name");
            }

            if (Texts.Any(t => t.Name == alias.Name))
            {
                Fail($"\"{alias.Name}\" cannot be both an alias and a text record");
            }
        }

        if (Aliases.GroupBy(c => c.Name).Any(g => g.Count() > 1))
        {
            Fail("each alias name may appear once");
        }
    }
}
