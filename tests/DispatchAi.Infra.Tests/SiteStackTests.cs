using System.Diagnostics;
using System.Text.Json;
using Amazon.CDK;
using Amazon.CDK.Assertions;
using DispatchAi.Infra;

namespace DispatchAi.Infra.Tests;

/// <summary>company-website task 1.1: the website, its build and its stack, checked offline.</summary>
public sealed class SiteStackTests
{
    private const string CertificateArn = "arn:aws:acm:us-east-1:123456789012:certificate/0f1e2d3c-4b5a-6978-8a9b-0c1d2e3f4a5b";

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "website", "build.mjs")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("website/build.mjs not found above the test folder");
    }

    private static (int Exit, string Output) Node(string arguments, string? stdin = null)
    {
        var start = new ProcessStartInfo("node", arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            WorkingDirectory = RepoRoot(),
        };
        using var process = Process.Start(start)!;
        if (stdin is not null)
        {
            process.StandardInput.Write(stdin);
            process.StandardInput.Close();
        }

        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, output.Result + error.Result);
    }

    private static Dictionary<string, string> ExampleConfig() =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(RepoRoot(), "website", "site.config.example.json")))!;

    /// <summary>Builds the website from the given details into a new temporary folder.</summary>
    private static (int Exit, string Output, string Dist) Build(Dictionary<string, string> config, string configName = "site.config.json")
    {
        var dir = Directory.CreateTempSubdirectory("site-test-").FullName;
        var configPath = Path.Combine(dir, configName);
        File.WriteAllText(configPath, JsonSerializer.Serialize(config));
        var dist = Path.Combine(dir, "dist");
        var (exit, output) = Node($"website/build.mjs \"{configPath}\" \"{dist}\"");
        return (exit, output, dist);
    }

    private static readonly Lazy<string> RealBuild = new(() =>
    {
        var (exit, output, dist) = Build(ExampleConfig());
        Assert.True(exit == 0, output);
        return dist;
    });

    private static readonly string[] Pages = ["index.html", "privacy.html", "sms-terms.html", "contact.html", "404.html"];

    // ---------- the website build ----------

    // spec "A reviewer opens any page"
    [Fact]
    public void Every_page_shows_the_company_details_and_links_the_privacy_policy_and_sms_terms()
    {
        var config = ExampleConfig();
        foreach (var page in Pages)
        {
            var html = File.ReadAllText(Path.Combine(RealBuild.Value, page));
            var footer = html[html.IndexOf("<footer", StringComparison.Ordinal)..];
            Assert.Contains("href=\"/privacy\"", footer, StringComparison.Ordinal);
            Assert.Contains("href=\"/sms-terms\"", footer, StringComparison.Ordinal);
            foreach (var key in new[] { "legalName", "email" })
            {
                Assert.Contains(config[key], footer, StringComparison.Ordinal);
            }

            Assert.DoesNotContain("{{", html, StringComparison.Ordinal);

            // Owner decision 2026-11-30: the company name and the support email only, no address or phone.
            Assert.DoesNotContain("href=\"tel:", html, StringComparison.Ordinal);
        }
    }

    // Owner decision 2026-11-30: the header shows the short name with its letter mark; the registered brand
    // ("... AI") stays everywhere else, because it must match the texting registration.
    [Fact]
    public void The_header_shows_the_short_name_and_the_footer_the_full_brand()
    {
        var html = File.ReadAllText(Path.Combine(RealBuild.Value, "index.html"));
        var header = html[html.IndexOf("<header", StringComparison.Ordinal)..html.IndexOf("</header>", StringComparison.Ordinal)];
        var footer = html[html.IndexOf("<footer", StringComparison.Ordinal)..];

        Assert.Contains("<span class=\"logo-mark\" aria-hidden=\"true\">C</span>Calldeck</a>", header, StringComparison.Ordinal);
        Assert.DoesNotContain("Calldeck AI", header, StringComparison.Ordinal);
        Assert.Contains("Calldeck AI is a product of Celestial AI LLC", footer, StringComparison.Ordinal);
    }

    // spec "A reviewer checks the SMS Terms", and the privacy sentence carriers look for
    [Fact]
    public void The_privacy_policy_and_sms_terms_hold_what_carriers_check()
    {
        var privacy = File.ReadAllText(Path.Combine(RealBuild.Value, "privacy.html"));
        Assert.Contains("No mobile information will be shared with third parties or affiliates for marketing or promotional purposes.", privacy, StringComparison.Ordinal);
        Assert.Contains("will not be shared with any third parties", privacy, StringComparison.Ordinal);

        var terms = File.ReadAllText(Path.Combine(RealBuild.Value, "sms-terms.html"));
        foreach (var required in new[]
                 {
                     "Would you like a text confirmation? Message and data rates may apply, and you can reply STOP anytime.", "Message frequency varies", "Message and data rates may apply",
                     "<strong>STOP</strong>", "<strong>HELP</strong>", "not liable for delayed or undelivered messages",
                     "Reply STOP to opt out.", "href=\"/privacy\"",
                 })
        {
            Assert.Contains(required, terms, StringComparison.Ordinal);
        }

        // Samples use placeholders, never a real customer's name (owner decision 2026-11-30).
        Assert.Contains("[Restaurant name] via Calldeck AI: order C-101", terms, StringComparison.Ordinal);
        Assert.DoesNotContain("Hyderabad", string.Concat(Pages.Select(p => File.ReadAllText(Path.Combine(RealBuild.Value, p)))), StringComparison.OrdinalIgnoreCase);
    }

    // spec "Gmail address", and the other refusals
    [Theory]
    [InlineData("email", "owner@gmail.com", "must be on the website's domain")]
    [InlineData("brand", "", "Missing in")]
    [InlineData("effectiveDate", "", "Missing in")]
    [InlineData("legalName", "  ", "Missing in")]
    public void The_build_refuses_incomplete_or_inconsistent_details(string key, string value, string message)
    {
        var config = ExampleConfig();
        config[key] = value;

        var (exit, output, dist) = Build(config);

        Assert.NotEqual(0, exit);
        Assert.Contains(message, output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(dist)); // nothing half-built
    }

    // design D7: the build says which details it used
    [Fact]
    public void The_build_records_whether_the_example_details_were_used()
    {
        var (exitReal, _, real) = Build(ExampleConfig());
        var (exitExample, _, example) = Build(ExampleConfig(), "site.config.example.json");

        Assert.Equal((0, 0), (exitReal, exitExample));
        Assert.False(JsonDocument.Parse(File.ReadAllText(Path.Combine(real, SiteStack.BuildInfoFile))).RootElement.GetProperty("example").GetBoolean());
        Assert.True(JsonDocument.Parse(File.ReadAllText(Path.Combine(example, SiteStack.BuildInfoFile))).RootElement.GetProperty("example").GetBoolean());
    }

    // spec "Unknown page": the 404 page works at any depth, because every link and the stylesheet are absolute
    [Fact]
    public void The_not_found_page_links_home_from_any_address()
    {
        var html = File.ReadAllText(Path.Combine(RealBuild.Value, "404.html"));
        Assert.Contains("href=\"/\"", html, StringComparison.Ordinal);
        Assert.Contains("<link rel=\"stylesheet\" href=\"/styles.css\">", html, StringComparison.Ordinal);
    }

    // Owner request 2026-11-30: addresses without ".html" (calldeckai.com/privacy, not /privacy.html or /index.html).
    [Fact]
    public void Every_link_uses_a_clean_address()
    {
        foreach (var page in Pages)
        {
            var html = File.ReadAllText(Path.Combine(RealBuild.Value, page));
            var links = System.Text.RegularExpressions.Regex.Matches(html, "href=\"([^\"]*)\"").Select(m => m.Groups[1].Value)
                .Where(h => !h.StartsWith("mailto:", StringComparison.Ordinal) && !h.StartsWith("data:", StringComparison.Ordinal) && !h.StartsWith("#", StringComparison.Ordinal))
                .ToList();

            Assert.NotEmpty(links);
            Assert.All(links, h => Assert.DoesNotContain(".html", h, StringComparison.Ordinal));
            Assert.All(links.Where(h => !h.StartsWith("https://", StringComparison.Ordinal)), h => Assert.StartsWith("/", h, StringComparison.Ordinal));
        }

        Assert.Contains("<link rel=\"canonical\" href=\"https://example.com/privacy\">", File.ReadAllText(Path.Combine(RealBuild.Value, "privacy.html")), StringComparison.Ordinal);
        Assert.Contains("<link rel=\"canonical\" href=\"https://example.com/\">", File.ReadAllText(Path.Combine(RealBuild.Value, "index.html")), StringComparison.Ordinal);
    }

    // ---------- whether the website is deployed (D7) ----------

    // spec "Deploy without real details"
    [Theory]
    [InlineData(null, false, false)]          // no build
    [InlineData("{\"example\":true}", false, false)]
    [InlineData("{\"example\":true}", true, true)]  // the owner asked for a preview
    [InlineData("{\"example\":false}", false, true)]
    [InlineData("{}", false, false)]            // unknown counts as the example
    [InlineData("not json", false, false)]
    [InlineData("{\"example\":\"false\"}", false, false)]
    public void The_website_is_deployed_only_from_real_details_or_an_asked_for_preview(string? buildInfo, bool preview, bool expected)
    {
        var dir = Directory.CreateTempSubdirectory("site-decide-").FullName;
        if (buildInfo is not null)
        {
            File.WriteAllText(Path.Combine(dir, SiteStack.BuildInfoFile), buildInfo);
        }

        var decision = SiteDeploy.Decide(dir, preview);

        Assert.Equal(expected, decision.Include);
        Assert.False(string.IsNullOrWhiteSpace(decision.Reason));
    }

    // ---------- the stack ----------

    private static (Template Template, string Outdir) Synth(string? domain = null, string? certificate = null)
    {
        var outdir = Directory.CreateTempSubdirectory("site-cdk-").FullName;
        var app = new App(new AppProps { Outdir = outdir });
        var stack = new SiteStack(app, SiteStack.Name, new SiteSettings(RealBuild.Value, domain, certificate),
            new StackProps { Env = new Amazon.CDK.Environment { Region = PilotStack.PilotRegion, Account = "123456789012" } });
        var template = Template.FromStack(stack);
        app.Synth();
        return (template, outdir);
    }

    private static readonly Lazy<Template> NoDomain = new(() => Synth().Template);

    private static readonly Lazy<Template> WithDomain = new(() => Synth("example.com", CertificateArn).Template);

    private static JsonElement Json(Template template) =>
        JsonDocument.Parse(JsonSerializer.Serialize(template.ToJSON())).RootElement;

    private static IEnumerable<JsonElement> Resources(Template template, string type) =>
        Json(template).GetProperty("Resources").EnumerateObject().Select(r => r.Value).Where(r => r.GetProperty("Type").GetString() == type);

    private static JsonElement Config(Template template) =>
        Resources(template, "AWS::CloudFront::Distribution").Single().GetProperty("Properties").GetProperty("DistributionConfig");

    // spec "Direct storage access"
    [Fact]
    public void The_bucket_is_private_and_read_only_by_cloudfront()
    {
        var template = NoDomain.Value;
        template.HasResourceProperties("AWS::S3::Bucket", new Dictionary<string, object>
        {
            ["PublicAccessBlockConfiguration"] = new Dictionary<string, object>
            {
                ["BlockPublicAcls"] = true, ["BlockPublicPolicy"] = true, ["IgnorePublicAcls"] = true, ["RestrictPublicBuckets"] = true,
            },
        });
        template.ResourceCountIs("AWS::CloudFront::OriginAccessControl", 1);

        var statements = Resources(template, "AWS::S3::BucketPolicy").Single().GetProperty("Properties").GetProperty("PolicyDocument").GetProperty("Statement").EnumerateArray().ToList();
        var allows = statements.Where(st => st.GetProperty("Effect").GetString() == "Allow").ToList();
        Assert.All(allows.Where(st => st.GetRawText().Contains("s3:GetObject", StringComparison.Ordinal)),
            st => Assert.Contains("cloudfront.amazonaws.com", st.GetProperty("Principal").GetRawText(), StringComparison.Ordinal));
        Assert.DoesNotContain(allows, st => st.GetProperty("Principal").GetRawText() is "\"*\"" or "{\"AWS\":\"*\"}");
        Assert.Contains(statements, st => st.GetProperty("Effect").GetString() == "Deny" && st.GetRawText().Contains("aws:SecureTransport", StringComparison.Ordinal));
        Assert.DoesNotContain("WebsiteConfiguration", Resources(template, "AWS::S3::Bucket").Single().GetRawText(), StringComparison.Ordinal);
    }

    // spec "Plain http", and the headers and TLS
    [Fact]
    public void The_website_is_https_only_with_security_headers()
    {
        const string securityHeaders = "67f7725c-6f97-4210-82d7-5512b31e9d03"; // AWS managed policy id
        var config = Config(NoDomain.Value);
        var behavior = config.GetProperty("DefaultCacheBehavior");

        Assert.Equal("redirect-to-https", behavior.GetProperty("ViewerProtocolPolicy").GetString());
        Assert.Equal(securityHeaders, behavior.GetProperty("ResponseHeadersPolicyId").GetString());
        Assert.Equal("index.html", config.GetProperty("DefaultRootObject").GetString());
        Assert.Equal("viewer-request", Assert.Single(behavior.GetProperty("FunctionAssociations").EnumerateArray()).GetProperty("EventType").GetString());
        Assert.Empty(Resources(NoDomain.Value, "AWS::ApiGatewayV2::Api")); // nothing dynamic behind it (D4)

        var tls = Config(WithDomain.Value).GetProperty("ViewerCertificate");
        Assert.Equal(("TLSv1.2_2021", "sni-only"), (tls.GetProperty("MinimumProtocolVersion").GetString(), tls.GetProperty("SslSupportMethod").GetString()));
    }

    // spec "Unknown page"
    [Fact]
    public void A_missing_file_shows_the_not_found_page_with_status_404()
    {
        var errors = Config(NoDomain.Value).GetProperty("CustomErrorResponses").EnumerateArray()
            .Select(e => (e.GetProperty("ErrorCode").GetInt32(), e.GetProperty("ResponseCode").GetInt32(), e.GetProperty("ResponsePagePath").GetString()))
            .Order().ToList();

        Assert.Equal([(403, 404, "/404.html"), (404, 404, "/404.html")], errors);
    }

    [Fact]
    public void The_build_record_is_never_uploaded()
    {
        var (_, outdir) = Synth();
        var assets = Directory.GetDirectories(outdir, "asset.*").Where(d => File.Exists(Path.Combine(d, "index.html"))).ToList();

        var asset = Assert.Single(assets);
        Assert.False(File.Exists(Path.Combine(asset, SiteStack.BuildInfoFile)));
        Assert.True(File.Exists(Path.Combine(asset, "privacy.html")));
        Resources(NoDomain.Value, "Custom::CDKBucketDeployment").Single();
    }

    [Fact]
    public void Without_a_domain_the_website_uses_its_cloudfront_address_and_no_dns()
    {
        var template = NoDomain.Value;

        Assert.False(Config(template).TryGetProperty("Aliases", out _));
        template.ResourceCountIs("AWS::Route53::HostedZone", 0);
        template.ResourceCountIs("AWS::Route53::RecordSet", 0);
        Assert.Contains("DomainName", Json(template).GetProperty("Outputs").GetProperty("SiteUrl").GetRawText(), StringComparison.Ordinal);
    }

    // spec "Custom domain", design D6
    [Fact]
    public void With_a_domain_the_website_answers_on_it_and_www_and_route_53_points_both_at_it()
    {
        var template = WithDomain.Value;
        var config = Config(template);

        Assert.Equal(["example.com", "www.example.com"], config.GetProperty("Aliases").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal(CertificateArn, config.GetProperty("ViewerCertificate").GetProperty("AcmCertificateArn").GetString());

        template.HasResource("AWS::Route53::HostedZone", new Dictionary<string, object>
        {
            ["DeletionPolicy"] = "Retain",
            ["Properties"] = Match.ObjectLike(new Dictionary<string, object> { ["Name"] = "example.com." }),
        });
        var records = Resources(template, "AWS::Route53::RecordSet").Select(r => r.GetProperty("Properties"))
            .Where(p => p.GetProperty("Name").ValueKind == JsonValueKind.String) // the DKIM records are named by SES at deploy time
            .Select(p => (p.GetProperty("Name").GetString(), p.GetProperty("Type").GetString(), p.GetProperty("AliasTarget").GetRawText().Contains("Cdn", StringComparison.Ordinal)))
            .Order().ToList();
        Assert.Equal([("example.com.", "A", true), ("example.com.", "AAAA", true), ("www.example.com.", "A", true), ("www.example.com.", "AAAA", true)], records);
        template.HasOutput("NameServers", Match.AnyValue());
        Assert.Equal("https://example.com", Json(template).GetProperty("Outputs").GetProperty("SiteUrl").GetProperty("Value").GetString());
    }

    // domain-email spec "Domain identity": SES signs mail from the domain; its three DKIM records are in the zone.
    [Fact]
    public void With_a_domain_ses_verifies_it_with_dkim_records_in_its_zone()
    {
        var template = WithDomain.Value;

        var identity = Resources(template, "AWS::SES::EmailIdentity").Single().GetProperty("Properties");
        Assert.Equal("example.com", identity.GetProperty("EmailIdentity").GetString());
        var dkim = Resources(template, "AWS::Route53::RecordSet").Select(r => r.GetProperty("Properties"))
            .Where(p => p.GetProperty("Name").ValueKind != JsonValueKind.String).ToList();
        Assert.Equal(3, dkim.Count);
        Assert.All(dkim, p => Assert.Equal("CNAME", p.GetProperty("Type").GetString()));
        Assert.All(dkim, p => Assert.Contains("DkimDNSTokenName", p.GetProperty("Name").GetRawText(), StringComparison.Ordinal));
        Assert.Empty(Resources(NoDomain.Value, "AWS::SES::EmailIdentity")); // no domain, no identity
    }

    [Theory]
    [InlineData("example.com", null, "go together")]
    [InlineData(null, CertificateArn, "go together")]
    [InlineData("www.example.com", CertificateArn, "plain domain")]
    [InlineData("https://example.com", CertificateArn, "plain domain")]
    [InlineData("example", CertificateArn, "plain domain")]
    [InlineData("example.com", "arn:aws:acm:us-east-2:123456789012:certificate/0f1e2d3c-4b5a-6978-8a9b-0c1d2e3f4a5b", "us-east-1")]
    public void A_wrong_domain_or_certificate_is_refused_before_anything_is_deployed(string? domain, string? certificate, string message)
    {
        var app = new App();
        var error = Assert.Throws<ArgumentException>(() => new SiteStack(app, SiteStack.Name, new SiteSettings(RealBuild.Value, domain, certificate)));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    // ---------- the domain's other records (D6): mail and certificate validation ----------

    private static string DnsFile(string json)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("site-dns-").FullName, "dns.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static readonly Lazy<Template> WithRecords = new(() =>
    {
        var app = new App();
        var dns = SiteDns.Load(Path.Combine(RepoRoot(), "website", "dns.json"));
        return Template.FromStack(new SiteStack(app, SiteStack.Name, new SiteSettings(RealBuild.Value, "calldeckai.com", CertificateArn, dns),
            new StackProps { Env = new Amazon.CDK.Environment { Region = PilotStack.PilotRegion, Account = "123456789012" } }));
    });

    // Moving the name servers must not stop the mailbox or the certificate's renewal.
    [Fact]
    public void The_mailbox_and_certificate_records_move_into_route_53_with_the_domain()
    {
        var records = Resources(WithRecords.Value, "AWS::Route53::RecordSet").Select(r => r.GetProperty("Properties"))
            .Where(p => p.GetProperty("Name").ValueKind == JsonValueKind.String) // the DKIM records are tested on their own
            .GroupBy(p => (p.GetProperty("Name").GetString()!, p.GetProperty("Type").GetString()!))
            .ToDictionary(g => g.Key, g => g.Single());

        var mx = records[("calldeckai.com.", "MX")].GetProperty("ResourceRecords").EnumerateArray().Select(v => v.GetString()).ToList();
        Assert.Equal(["5 mx1.hostinger.com", "10 mx2.hostinger.com"], mx);
        Assert.Equal(["\"v=spf1 include:_spf.mail.hostinger.com ~all\""],
            records[("calldeckai.com.", "TXT")].GetProperty("ResourceRecords").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(["\"v=DMARC1; p=none\""],
            records[("_dmarc.calldeckai.com.", "TXT")].GetProperty("ResourceRecords").EnumerateArray().Select(v => v.GetString()));

        string Cname(string name) => records[(name, "CNAME")].GetProperty("ResourceRecords")[0].GetString()!;
        foreach (var key in new[] { "a", "b", "c" })
        {
            Assert.Equal($"hostingermail-{key}.dkim.mail.hostinger.com", Cname($"hostingermail-{key}._domainkey.calldeckai.com."));
        }

        Assert.Equal("autodiscover.mail.hostinger.com", Cname("autodiscover.calldeckai.com."));
        Assert.Equal("autoconfig.mail.hostinger.com", Cname("autoconfig.calldeckai.com."));
        Assert.EndsWith(".acm-validations.aws", Cname("_d1b8e9ea3f9c9dff34b03fc2d4c62104.calldeckai.com."), StringComparison.Ordinal);
        Assert.EndsWith(".acm-validations.aws", Cname("_a1179e33c6c804f6cdfe6e5ae998b506.www.calldeckai.com."), StringComparison.Ordinal);

        // The website still owns the domain and www; the parked page's records are not carried over.
        Assert.Equal(2 + 2 + 1 + 2 + 7, records.Count);
        Assert.DoesNotContain("2.57.91.91", Json(WithRecords.Value).GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"aliases":[{"name":"www","target":"calldeckai.com"}]}""", "subdomain other than www")]
    [InlineData("""{"aliases":[{"name":"","target":"x.example.com"}]}""", "subdomain other than www")]
    [InlineData("""{"aliases":[{"name":"mail","target":"not a host"}]}""", "the target a host name")]
    [InlineData("""{"aliases":[{"name":"a","target":"x.example.com"},{"name":"A","target":"y.example.com"}]}""", "each alias name may appear once")]
    [InlineData("""{"texts":[{"name":"","values":["a"]},{"name":"","values":["b"]}]}""", "may appear once")]
    [InlineData("""{"texts":[{"name":"_dmarc","values":[]}]}""", "1+ values")]
    [InlineData("""{"texts":[{"name":"x","values":["a"]}],"aliases":[{"name":"x","target":"y.example.com"}]}""", "both an alias and a text record")]
    [InlineData("""{"mailServers":[{"priority":5,"host":"mx1"}]}""", "not a host name")]
    [InlineData("""{"mailServers":[{"priority":70000,"host":"mx1.hostinger.com"}]}""", "priority 0-65535")]
    public void A_wrong_record_is_refused_before_anything_is_deployed(string json, string message)
    {
        var error = Assert.Throws<ArgumentException>(() => SiteDns.Load(DnsFile(json)));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_text_value_is_refused()
    {
        var error = Assert.Throws<ArgumentException>(() => SiteDns.Load(DnsFile($$"""{"texts":[{"name":"x","values":["{{new string('a', 256)}}"]}]}""")));

        Assert.Contains("1-255 characters", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Record_names_and_targets_are_normalized()
    {
        var dns = SiteDns.Load(DnsFile("""{"mailServers":[{"priority":5,"host":"MX1.Hostinger.com."}],"aliases":[{"name":" AutoConfig ","target":"autoconfig.mail.hostinger.com."}]}"""));

        Assert.Equal("mx1.hostinger.com", dns.MailServers.Single().Host);
        Assert.Equal(("autoconfig", "autoconfig.mail.hostinger.com"), (dns.Aliases.Single().Name, dns.Aliases.Single().Target));
    }

    // ---------- the request function (D3), run as CloudFront would ----------

    private static JsonElement RunFunction(string host, string uri, string querystring = "{}")
    {
        var script = SiteStack.RequestFunctionCode + $$"""

            var event = { request: { uri: {{JsonSerializer.Serialize(uri)}}, headers: { host: { value: {{JsonSerializer.Serialize(host)}} } }, querystring: {{querystring}} } };
            process.stdout.write(JSON.stringify(handler(event)));
            """;
        var (exit, output) = Node("-", script);
        Assert.True(exit == 0, output);
        return JsonDocument.Parse(output).RootElement;
    }

    // spec "Short address"
    [Theory]
    [InlineData("/privacy", "/privacy.html")]
    [InlineData("/sms-terms", "/sms-terms.html")]
    [InlineData("/contact", "/contact.html")]
    [InlineData("/", "/")]
    [InlineData("/styles.css", "/styles.css")]
    [InlineData("/legal/privacy", "/legal/privacy.html")]
    [InlineData("/v1.2/terms", "/v1.2/terms.html")]
    public void Short_addresses_get_their_page(string uri, string expected)
    {
        var result = RunFunction("d1234.cloudfront.net", uri);

        Assert.Equal(expected, result.GetProperty("uri").GetString());
    }

    // Owner request: old ".html" addresses move permanently to the clean ones, with the query kept.
    [Theory]
    [InlineData("/index.html", "{}", "/")]
    [InlineData("/privacy.html", "{}", "/privacy")]
    [InlineData("/sms-terms.html", "{\"a\":{\"value\":\"1\"}}", "/sms-terms?a=1")]
    [InlineData("/legal/index.html", "{}", "/legal/")]
    public void Old_html_addresses_are_redirected_to_clean_ones(string uri, string query, string location)
    {
        var result = RunFunction("calldeckai.com", uri, query);

        Assert.Equal(301, result.GetProperty("statusCode").GetInt32());
        Assert.Equal(location, result.GetProperty("headers").GetProperty("location").GetProperty("value").GetString());
    }

    // spec "www address"
    [Theory]
    [InlineData("/privacy", "{}", "https://example.com/privacy")]
    [InlineData("/", "{}", "https://example.com/")]
    [InlineData("/", "{\"a\":{\"value\":\"1\"},\"b\":{\"value\":\"x\",\"multiValue\":[{\"value\":\"x\"},{\"value\":\"y\"}]}}", "https://example.com/?a=1&b=x&b=y")]
    [InlineData("/", "{\"flag\":{\"value\":\"\"}}", "https://example.com/?flag")]
    public void Www_is_redirected_permanently_to_the_plain_domain_with_the_same_path(string uri, string query, string location)
    {
        var result = RunFunction("www.example.com", uri, query);

        Assert.Equal(301, result.GetProperty("statusCode").GetInt32());
        Assert.Equal(location, result.GetProperty("headers").GetProperty("location").GetProperty("value").GetString());
    }

    [Fact]
    public void The_plain_domain_is_not_redirected()
    {
        var result = RunFunction("example.com", "/privacy");

        Assert.False(result.TryGetProperty("statusCode", out _));
        Assert.Equal("/privacy.html", result.GetProperty("uri").GetString());
    }
}
