// The CDK runs on one shared jsii (Node.js) runtime that is not safe for parallel use: two test classes synthesizing at
// the same time break its pipe ("Unexpected error communicating with jsii-runtime"). Run this project's tests in series.
[assembly: Xunit.CollectionBehavior(Xunit.CollectionBehavior.CollectionPerAssembly)]
