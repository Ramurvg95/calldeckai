using System.Text.RegularExpressions;
using Amazon.CDK;
using Amazon.CDK.AWS.CertificateManager;
using Amazon.CDK.AWS.CloudFront;
using Amazon.CDK.AWS.CloudFront.Origins;
using Amazon.CDK.AWS.Route53;
using Amazon.CDK.AWS.Route53.Targets;
using Amazon.CDK.AWS.S3;
using Amazon.CDK.AWS.S3.Deployment;
using Amazon.CDK.AWS.SES;
using Constructs;
using Distribution = Amazon.CDK.AWS.CloudFront.Distribution;

namespace DispatchAi.Infra;

/// <summary>What the website stack needs (company-website).</summary>
/// <param name="AssetPath">The website build (<c>website/dist</c>).</param>
/// <param name="Domain">The company's domain, e.g. <c>example.com</c>; null until it is bought.</param>
/// <param name="CertificateArn">An ACM certificate in us-east-1 covering the domain and www (design D5); null with no domain.</param>
/// <param name="Dns">The domain's other records (mail, certificate validation), made in its Route 53 zone.</param>
public sealed record SiteSettings(string AssetPath, string? Domain = null, string? CertificateArn = null, SiteDns? Dns = null);

/// <summary>
/// The public company website that carriers review before approving texting (company-website): a private bucket read
/// by CloudFront only (D2), short addresses and the www redirect in one function (D3), a 404 page (D4), and, once a
/// domain is given, its Route 53 zone and records (D6). Separate from the pilot so neither can break the other (D1).
/// </summary>
public sealed class SiteStack : Stack
{
    public const string Name = "DispatchAiSite";

    /// <summary>The build's own record, read by Program.cs (D7); never uploaded.</summary>
    public const string BuildInfoFile = "site-build.json";

    /// <summary>
    /// The viewer-request function (D3): a www host is sent (301) to the plain domain with the same path and query; an
    /// old ".html" address is sent (301) to its clean address ("/privacy.html" to "/privacy", "/index.html" to "/"); a
    /// path whose last segment has no dot gets ".html" inside CloudFront. "/" is left to the default root object.
    /// </summary>
    public const string RequestFunctionCode = """
        function query(r) {
          var parts = [];
          for (var key in r.querystring) {
            var q = r.querystring[key];
            var values = q.multiValue ? q.multiValue : [q];
            for (var i = 0; i < values.length; i++) {
              parts.push(values[i].value === '' ? key : key + '=' + values[i].value);
            }
          }
          return parts.length ? '?' + parts.join('&') : '';
        }
        function moved(location) {
          return { statusCode: 301, statusDescription: 'Moved Permanently', headers: { location: { value: location } } };
        }
        function handler(event) {
          var r = event.request;
          var host = r.headers.host ? r.headers.host.value : '';
          if (host.indexOf('www.') === 0) {
            return moved('https://' + host.substring(4) + r.uri + query(r));
          }
          if (r.uri.length > 5 && r.uri.substring(r.uri.length - 5) === '.html') {
            var clean = r.uri.substring(0, r.uri.length - 5);
            if (clean.substring(clean.length - 6) === '/index') {
              clean = clean.substring(0, clean.length - 5);
            }
            return moved(clean + query(r));
          }
          var last = r.uri.substring(r.uri.lastIndexOf('/') + 1);
          if (last !== '' && last.indexOf('.') === -1) {
            r.uri = r.uri + '.html';
          }
          return r;
        }
        """;

    public SiteStack(Construct scope, string id, SiteSettings settings, IStackProps? props = null)
        : base(scope, id, props)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var domain = CheckDomain(settings);

        Bucket = new Bucket(this, "Files", new BucketProps
        {
            BlockPublicAccess = BlockPublicAccess.BLOCK_ALL,
            Encryption = BucketEncryption.S3_MANAGED,
            EnforceSSL = true,
            RemovalPolicy = RemovalPolicy.DESTROY, // only the build: a deploy puts it back
            AutoDeleteObjects = true,
        });

        var requests = new Amazon.CDK.AWS.CloudFront.Function(this, "Requests", new Amazon.CDK.AWS.CloudFront.FunctionProps
        {
            Runtime = FunctionRuntime.JS_2_0,
            Code = FunctionCode.FromInline(RequestFunctionCode),
            Comment = "Short addresses and the www redirect (company-website D3)",
        });

        // S3 answers a missing file with 403 when CloudFront may not list the bucket: both become the 404 page (D4).
        ErrorResponse NotFound(double status) => new()
        {
            HttpStatus = status,
            ResponseHttpStatus = 404,
            ResponsePagePath = "/404.html",
            Ttl = Duration.Minutes(5),
        };

        Website = new Distribution(this, "Cdn", new DistributionProps
        {
            Comment = "Company website",
            DefaultRootObject = "index.html",
            PriceClass = PriceClass.PRICE_CLASS_100,
            DomainNames = domain is null ? null : [domain, "www." + domain],
            Certificate = domain is null ? null : Certificate.FromCertificateArn(this, "Certificate", settings.CertificateArn!),
            MinimumProtocolVersion = SecurityPolicyProtocol.TLS_V1_2_2021,
            DefaultBehavior = new BehaviorOptions
            {
                Origin = S3BucketOrigin.WithOriginAccessControl(Bucket),
                ViewerProtocolPolicy = ViewerProtocolPolicy.REDIRECT_TO_HTTPS,
                CachePolicy = CachePolicy.CACHING_OPTIMIZED,
                ResponseHeadersPolicy = ResponseHeadersPolicy.SECURITY_HEADERS,
                FunctionAssociations = [new FunctionAssociation { Function = requests, EventType = FunctionEventType.VIEWER_REQUEST }],
            },
            ErrorResponses = [NotFound(403), NotFound(404)],
        });

        _ = new BucketDeployment(this, "Upload", new BucketDeploymentProps
        {
            DestinationBucket = Bucket,
            Sources = [Source.Asset(settings.AssetPath, new Amazon.CDK.AWS.S3.Assets.AssetOptions { Exclude = [BuildInfoFile] })],
            Distribution = Website,
            DistributionPaths = ["/*"],
        });

        _ = new CfnOutput(this, "SiteUrl", new CfnOutputProps
        {
            Value = "https://" + (domain ?? Website.DistributionDomainName),
            Description = "The company website",
        });

        if (domain is not null)
        {
            Dns(domain, settings.Dns ?? SiteDns.None);
        }
    }

    public Bucket Bucket { get; }

    public Distribution Website { get; }

    /// <summary>
    /// Route 53 for the domain (D6): the zone is kept when the stack is removed, because its name servers are set at the
    /// registrar; the plain domain and www point at the website over IPv4 and IPv6; the domain's other records (mail and
    /// certificate validation) are carried over so nothing stops working when the name servers move.
    /// </summary>
    private void Dns(string domain, SiteDns records)
    {
        var zone = new PublicHostedZone(this, "Zone", new PublicHostedZoneProps { ZoneName = domain, Comment = "Company website and email" });
        zone.ApplyRemovalPolicy(RemovalPolicy.RETAIN);

        var target = RecordTarget.FromAlias(new CloudFrontTarget(Website));
        foreach (var (name, recordName) in new[] { ("Apex", (string?)null), ("Www", "www") })
        {
            _ = new ARecord(this, name + "A", new ARecordProps { Zone = zone, RecordName = recordName, Target = target });
            _ = new AaaaRecord(this, name + "Aaaa", new AaaaRecordProps { Zone = zone, RecordName = recordName, Target = target });
        }

        if (records.MailServers.Count > 0)
        {
            _ = new MxRecord(this, "Mail", new MxRecordProps
            {
                Zone = zone,
                Values = [.. records.MailServers.Select(m => new MxRecordValue { Priority = m.Priority, HostName = m.Host })],
                Ttl = Duration.Hours(1),
            });
        }

        for (var i = 0; i < records.Texts.Count; i++)
        {
            var txt = records.Texts[i];
            _ = new TxtRecord(this, $"Text{i}", new TxtRecordProps
            {
                Zone = zone,
                RecordName = txt.Name == "" ? null : txt.Name,
                Values = [.. txt.Values],
                Ttl = Duration.Hours(1),
            });
        }

        for (var i = 0; i < records.Aliases.Count; i++)
        {
            var alias = records.Aliases[i];
            _ = new CnameRecord(this, $"Alias{i}", new CnameRecordProps
            {
                Zone = zone,
                RecordName = alias.Name,
                DomainName = alias.Target,
                Ttl = Duration.Minutes(5),
            });
        }

        // domain-email: the domain as an SES identity with Easy DKIM; its three DKIM records go into this zone, so mail
        // from any address on the domain (notifications@) is signed and trusted, and SES production access can be asked.
        _ = new EmailIdentity(this, "MailDomain", new EmailIdentityProps { Identity = Identity.PublicHostedZone(zone) });

        _ = new CfnOutput(this, "NameServers", new CfnOutputProps
        {
            Value = Fn.Join(" ", zone.HostedZoneNameServers!),
            Description = "Set these four as the domain's name servers at the registrar (Hostinger)",
        });
    }

    /// <summary>Both or neither (a domain without a certificate cannot serve https); the certificate must be in us-east-1.</summary>
    private static string? CheckDomain(SiteSettings settings)
    {
        var (domain, arn) = (settings.Domain?.Trim().ToLowerInvariant(), settings.CertificateArn?.Trim());
        if (string.IsNullOrEmpty(domain) && string.IsNullOrEmpty(arn))
        {
            return null;
        }

        if (string.IsNullOrEmpty(domain) || string.IsNullOrEmpty(arn))
        {
            throw new ArgumentException("siteDomain and siteCertificateArn go together: give both, or neither for the CloudFront address.");
        }

        if (!Regex.IsMatch(domain, @"^(?!www\.)[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)+$"))
        {
            throw new ArgumentException($"siteDomain must be the plain domain, like example.com (no https://, no www.): \"{domain}\"");
        }

        if (!Regex.IsMatch(arn, @"^arn:aws:acm:us-east-1:\d{12}:certificate/[0-9a-f-]{36}$"))
        {
            throw new ArgumentException("siteCertificateArn must be an ACM certificate in us-east-1 (CloudFront uses only those).");
        }

        return domain;
    }
}
