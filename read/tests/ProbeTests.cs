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
    public void A_drive_without_rules_says_where_to_move()
    {
        Assert.Equal("無法啟動：步驟 11（Folder），代碼 50。請移到 NTFS 磁碟", Findings.NotStarted(StartStep.Folder, 50));
        Assert.DoesNotContain("NTFS", Findings.NotStarted(StartStep.Folder, 5));
        Assert.DoesNotContain("NTFS", Findings.NotStarted(StartStep.Create, 50));
    }
}
