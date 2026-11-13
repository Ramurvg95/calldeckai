using Amazon.CDK;
using DispatchAi.Infra;

// The AWS pilot (deploy-aws-pilot). One stack in us-east-1; the account comes from the owner's credentials at deploy
// time, so `cdk synth` needs none.
var app = new App();
var apiAsset = app.Node.TryGetContext("apiAsset") as string ?? "artifacts/api";
var webAsset = app.Node.TryGetContext("webAsset") as string ?? "../web/dist";
_ = new PilotStack(app, PilotStack.Name, new PilotSettings(apiAsset, webAsset), new StackProps
{
    Env = new Amazon.CDK.Environment { Region = PilotStack.PilotRegion },
    Description = "Dispatch AI pilot (deploy-aws-pilot): API, data, sign-in and dashboard.",
});
app.Synth();
