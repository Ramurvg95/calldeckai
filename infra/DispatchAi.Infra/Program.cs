using Amazon.CDK;
using DispatchAi.Infra;

// The AWS pilot (deploy-aws-pilot) and the company website (company-website): two stacks in us-east-2; the account
// comes from the owner's credentials at deploy time, so `cdk synth` needs none. Deploy commands name the stack.
var app = new App();
var apiAsset = app.Node.TryGetContext("apiAsset") as string ?? "artifacts/api";
var webAsset = app.Node.TryGetContext("webAsset") as string ?? "../web/dist";
var env = new Amazon.CDK.Environment { Region = PilotStack.PilotRegion };
// domain-email: -c senderOnVerifiedDomain=true once the sender's domain is verified by the website stack.
var senderOnDomain = app.Node.TryGetContext("senderOnVerifiedDomain") as string == "true";
_ = new PilotStack(app, PilotStack.Name, new PilotSettings(apiAsset, webAsset, senderOnDomain), new StackProps
{
    Env = env,
    Description = "Dispatch AI pilot (deploy-aws-pilot): API, data, sign-in and dashboard.",
});

// The website only when it may be published (company-website D7): built from the real details, or a preview the owner
// asked for with -c sitePreview=true. The example details hold a fake address and must not go live by accident.
var siteAsset = app.Node.TryGetContext("siteAsset") as string ?? "../website/dist";
var site = SiteDeploy.Decide(siteAsset, app.Node.TryGetContext("sitePreview") as string == "true");
if (site.Include)
{
    // The domain's mail and certificate records (website/dns.json) go into its Route 53 zone with it (D6).
    var siteDomain = app.Node.TryGetContext("siteDomain") as string;
    var dnsFile = app.Node.TryGetContext("siteDns") as string ?? "../website/dns.json";
    _ = new SiteStack(app, SiteStack.Name, new SiteSettings(
        siteAsset,
        siteDomain,
        app.Node.TryGetContext("siteCertificateArn") as string,
        string.IsNullOrWhiteSpace(siteDomain) || !File.Exists(dnsFile) ? null : SiteDns.Load(dnsFile)), new StackProps
    {
        Env = env,
        Description = "Company website (company-website): the pages carriers review before approving texting.",
    });
}
else
{
    Console.Error.WriteLine($"{SiteStack.Name} is not defined: {site.Reason}");
}

app.Synth();
