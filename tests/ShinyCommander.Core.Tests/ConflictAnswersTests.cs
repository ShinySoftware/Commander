using ShinyCommander.Core.Operations;

namespace ShinyCommander.Core.Tests;

/// <summary>Clashes checked up front (Finder copies) - asked once each, with the "…all" answers remembered.</summary>
public class ConflictAnswersTests
{
    static FileConflict Clash(DateTime source, DateTime target) => new("/a/x", 1, source, "/b/x", 1, target);

    static readonly DateTime Older = new(2020, 1, 1);
    static readonly DateTime Newer = new(2024, 1, 1);

    static (ConflictAnswers Answers, Func<int> Asked) Answering(params ConflictAction[] replies)
    {
        var asked = 0;
        var answers = new ConflictAnswers((_, _) => Task.FromResult(replies[Math.Min(asked++, replies.Length - 1)]));
        return (answers, () => asked);
    }

    [Theory]
    [InlineData(ConflictAction.Overwrite)]
    [InlineData(ConflictAction.Skip)]
    [InlineData(ConflictAction.KeepBoth)]
    public async Task A_single_answer_is_asked_every_time(ConflictAction reply)
    {
        var (answers, asked) = Answering(reply);
        (await answers.AskAsync(Clash(Newer, Older))).ShouldBe(reply);
        (await answers.AskAsync(Clash(Newer, Older))).ShouldBe(reply);
        asked().ShouldBe(2);
    }

    [Theory]
    [InlineData(ConflictAction.OverwriteAll, ConflictAction.Overwrite)]
    [InlineData(ConflictAction.SkipAll, ConflictAction.Skip)]
    public async Task An_all_answer_is_remembered(ConflictAction reply, ConflictAction expected)
    {
        var (answers, asked) = Answering(reply);
        (await answers.AskAsync(Clash(Newer, Older))).ShouldBe(expected);
        (await answers.AskAsync(Clash(Older, Newer))).ShouldBe(expected);
        asked().ShouldBe(1);
    }

    [Fact]
    public async Task Overwrite_all_older_replaces_only_older_targets()
    {
        var (answers, asked) = Answering(ConflictAction.OverwriteAllOlder);
        (await answers.AskAsync(Clash(Newer, Older))).ShouldBe(ConflictAction.Overwrite);
        (await answers.AskAsync(Clash(Older, Newer))).ShouldBe(ConflictAction.Skip);
        asked().ShouldBe(1);
    }

    [Fact]
    public async Task Cancel_throws()
    {
        var (answers, _) = Answering(ConflictAction.Cancel);
        await Should.ThrowAsync<OperationCanceledException>(() => answers.AskAsync(Clash(Newer, Older)));
    }

    [Fact]
    public void A_clash_is_only_there_when_the_target_exists()
    {
        using var tmp = new TempDir();
        var source = tmp.File("a/x.txt", "12345");
        tmp.Dir("b");
        ConflictAnswers.Between(source, Path.Combine(tmp.Path, "b", "x.txt")).ShouldBeNull();

        var target = tmp.File("b/x.txt", "12");
        var clash = ConflictAnswers.Between(source, target).ShouldNotBeNull();
        clash.SourceSize.ShouldBe(5);
        clash.TargetSize.ShouldBe(2);
    }
}
