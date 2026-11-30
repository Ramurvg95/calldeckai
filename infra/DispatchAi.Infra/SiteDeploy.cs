using System.Text.Json;

namespace DispatchAi.Infra;

/// <summary>Whether the website build may be deployed (company-website D7).</summary>
public static class SiteDeploy
{
    public sealed record Decision(bool Include, string Reason);

    /// <summary>
    /// Only a build from the real details, or the example details when the owner asks for a preview. No build record, an
    /// unreadable one, or one that does not say <c>"example": false</c> counts as the example.
    /// </summary>
    public static Decision Decide(string assetPath, bool preview)
    {
        var info = Path.Combine(assetPath, SiteStack.BuildInfoFile);
        if (!File.Exists(info))
        {
            return new(false, $"no website build at {info}; run: node website/build.mjs");
        }

        bool example;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(info));
            example = !(json.RootElement.TryGetProperty("example", out var e) && e.ValueKind == JsonValueKind.False);
        }
        catch (JsonException)
        {
            example = true;
        }

        if (!example)
        {
            return new(true, "built from the real details");
        }

        return preview
            ? new(true, "a preview of the example details (sitePreview=true)")
            : new(false, "built from the example details; fill website/site.config.json and build again, or pass -c sitePreview=true for a preview");
    }
}
