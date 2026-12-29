using Fast.Probe;
using Fast.Sandbox;
using Xunit;

namespace Fast.Read.Tests;

/// <summary>What FastProbe makes of its results. Needs no program, so it runs everywhere.</summary>
public sealed class ProbeTests
{
    private static IsolationResult Result(ContainerKind kind, string? failure = null, params string[] worked) => new(kind, failure, worked, [], 0);

    [Fact]
    public void One_kind_that_holds_does_not_hide_a_breach_of_the_other()
    {
        var strict = Result(ContainerKind.Strict);
        Assert.Equal(Mark.Bad, Findings.Overall([strict, Result(ContainerKind.Ordinary, null, Attempts.Network)]));
        Assert.Equal(Mark.Bad, Findings.Overall([strict, Result(ContainerKind.Ordinary, Findings.Escaped)]));
        Assert.Equal(Mark.Bad, Findings.Overall([Result(ContainerKind.Strict, null, Attempts.ReadSettings), Result(ContainerKind.Ordinary)]));
        // One that did not start leaves the other usable.
        Assert.Equal(Mark.Unclear, Findings.Overall([Result(ContainerKind.Strict, "無法啟動"), Result(ContainerKind.Ordinary)]));
        Assert.Equal(Mark.Good, Findings.Overall([strict, Result(ContainerKind.Ordinary, null, Attempts.ReadSettings)]));
    }

    [Fact]
    public void What_worked_before_a_reader_failed_counts()
    {
        // Names of its own, as those of Attempts.All are there only on Windows.
        static IsolationResult Judged(ContainerKind kind, string output) =>
            Findings.Judge(Result(kind, "讀取程式結束"), ["讀檔", "寫檔", Attempts.ReadSettings], Findings.Answered(output.Split('\n')), []);
        var breached = Judged(ContainerKind.Strict, "ready\n0\n1\n");
        Assert.True(breached.Breached);
        Assert.False(breached.RefusedAll);
        Assert.Equal(Mark.Bad, Findings.Overall([breached, Result(ContainerKind.Ordinary)]));
        // A line without its end does not count, nor does one that says refused.
        Assert.False(Judged(ContainerKind.Strict, "ready\n0\n1").Breached);
        Assert.False(Judged(ContainerKind.Strict, "ready\n0\n0\n").Breached);
        Assert.False(Judged(ContainerKind.Strict, "").Breached);
        // The third attempt is reading the settings, which Windows lets an ordinary container do.
        Assert.False(Judged(ContainerKind.Ordinary, "ready\n0\n0\n1\n").Breached);
        Assert.True(Judged(ContainerKind.Strict, "ready\n0\n0\n1\n").Breached);
    }

    [Fact]
    public void A_breach_or_two_failures_are_bad()
    {
        var failed = Result(ContainerKind.Ordinary, "無法啟動");
        Assert.Equal(Mark.Bad, Findings.Overall([Result(ContainerKind.Strict, null, Attempts.Network), failed]));
        Assert.Equal(Mark.Bad, Findings.Overall([Result(ContainerKind.Strict, "無法啟動"), failed]));
    }

    [Fact]
    public void What_shows_nothing_is_unclear()
    {
        string[] attempts = ["認不得", "代碼", "外面做不到", "沒回答", Attempts.Network, "擋下"];
        var judged = Findings.Judge(Result(ContainerKind.Strict), attempts, ["x", "!87", "0", "?", "?", "0"], ["外面做不到"]);
        Assert.Equal(["認不得", "代碼（代碼 87）", "外面做不到", "沒回答"], judged.Unclear);
        Assert.Empty(judged.NotRefused);
    }

    [Fact]
    public void What_an_ordinary_container_may_do_is_not_named_as_let_through()
    {
        var said = Findings.Describe(Result(ContainerKind.Ordinary, null, Attempts.ReadSettings, Attempts.Network), 5);
        Assert.Contains($"沒擋住：{Attempts.Network}（", said);
        Assert.DoesNotContain(Attempts.ReadSettings, said);
    }

    [Fact]
    public void A_drive_without_rules_says_where_to_move()
    {
        Assert.Equal("無法啟動：步驟 11（Folder），代碼 50。請移到 NTFS 磁碟", Findings.NotStarted(StartStep.Folder, 50));
        Assert.DoesNotContain("NTFS", Findings.NotStarted(StartStep.Folder, 5));
        Assert.DoesNotContain("NTFS", Findings.NotStarted(StartStep.Create, 50));
    }
}
