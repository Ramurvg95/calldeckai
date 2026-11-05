using DispatchAi.Api.Webhooks.Tools;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Telephony;

/// <summary>
/// The check that keeps invented free-text answers out of the session, with the answers seen on the real test calls
/// (docs/manual-e2e-test.md, findings). <c>started_when</c> is a plumbing text question.
/// </summary>
public sealed class AnswerGroundingTests
{
    private static readonly Lazy<IntakeOfferings> Plumbing = new(() =>
    {
        var root = FindRoot();
        var registry = new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(root, "workflows", "trades")));
        return new IntakeOfferings([registry.GetLatest("plumbing")!], [.. registry.Latest]);
    });

    [Theory]
    // Call 2: real answers that the first version wrongly rejected.
    [InlineData("No.", "No gate code")]
    [InlineData("No.", "no")]
    [InlineData("Nothing.", "none")]
    [InlineData("No gate code.", "No gate code")]
    [InlineData("1 2 3 4 is the gate code.", "1234")]
    [InlineData("It's 4-4-1-9.", "Gate code 4419")]
    [InlineData("About an hour ago.", "about an hour ago")]
    [InlineData("Since last night, I think", "since last night")]
    public void Answers_in_the_callers_words_are_kept(string statement, string value)
    {
        var (grounded, rejected) = Check(statement, value);

        Assert.Empty(rejected);
        Assert.Single(grounded.Answers);
    }

    [Theory]
    // Call 1: the model recorded a gate code the caller never said.
    [InlineData("Yeah.", "The gate code is 1234")]
    [InlineData("No.", "The gate code is 1234")]
    [InlineData("Yes.", "about an hour ago")]
    [InlineData("1 2 3 5", "1234")]
    [InlineData(null, "about an hour ago")]
    public void Answers_the_caller_did_not_give_are_rejected(string? statement, string value)
    {
        var (grounded, rejected) = Check(statement, value);

        Assert.Equal(("started_when", AnswerGrounding.Reason), (Assert.Single(rejected).QuestionId, rejected[0].Reason));
        Assert.Empty(grounded.Answers);
    }

    [Fact]
    public void Choice_and_boolean_answers_are_not_checked()
    {
        var update = new IntakeUpdate("yes", [new SubmittedAnswer("leak_location", AnswerValue.Of("ceiling")), new SubmittedAnswer("water_flowing_now", AnswerValue.Of(true))]);

        var (grounded, rejected) = AnswerGrounding.Check(update, Plumbing.Value);

        Assert.Empty(rejected);
        Assert.Equal(2, grounded.Answers.Count);
    }

    private static (IntakeUpdate Grounded, IReadOnlyList<RejectedAnswer> Rejected) Check(string? statement, string value) =>
        AnswerGrounding.Check(new IntakeUpdate(statement, [new SubmittedAnswer("started_when", AnswerValue.Of(value))]), Plumbing.Value);

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DispatchAi.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (DispatchAi.slnx) not found.");
    }
}
