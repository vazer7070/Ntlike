using Ntlike.Core.Linux.Files;

namespace Ntlike.Core.Tests.Linux.Files;

/// <summary>Retraits : même verdict dans la page et dans l'image.</summary>
public sealed class LinuxPathRulesTests
{
    private static readonly string[] Tree =
    [
        "/a/b/c/1", "/a/b/c/z.pyc", "/a/b/2", "/a/d/3.pyc", "/a/.caché", "/a/[x]", "/a/x", "/doc/bash/copyright", "/doc/bash/README", "/doc/zsh/copyright", "/doc/zsh/x/copyright", "/vide/fin",
    ];

    public static TheoryData<string> Lists() => new(
        "/a",
        "/a/",
        "/a|!/a/b",
        "/a|!/a/b|/a/b/c",
        "/a|!/a/b|/a/b/c|!/a/b/c/1",
        "!/a/b|/a",
        "/a/*",
        "/a/*|!/a/.caché",
        "/a/[x]",
        "/a/[*",
        "/a/?",
        "/**/*.pyc",
        "/**/*.pyc|!/a/b/**",
        "/a/**",
        "/doc/**/copyright",
        "/doc/*|!/doc/bash*",
        "/doc|!/doc/*/copyright",
        "/doc|!/doc/**/copyright",
        "/doc|!/doc/*/copyright|/doc/zsh",
        "/*|!/doc",
        "/absent|/a/absent/*");

    [Theory]
    [MemberData(nameof(Lists))]
    public void Page_and_image_agree(string list)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        foreach (var file in Tree)
        {
            trial.WithFile(file);
        }

        var before = trial.All().ToList();
        var lines = list.Split('|').Select(l => l[0] == '!' ? "!" + trial.In(l[1..]) : trial.In(l)).ToList();
        trial.Run(LinuxStepTrial.Plan(l => l.Files.Remove.AddRange(lines)));
        var left = trial.All().ToHashSet(StringComparer.Ordinal);

        var rules = new LinuxPathRules(lines);
        foreach (var item in before)
        {
            var state = rules.Evaluate(trial.In(item)).State;
            if (Directory.Exists(trial.In(item)) || state != LinuxPathState.Partial)
            {
                Assert.True(left.Contains(item) == (state != LinuxPathState.Removed) || state == LinuxPathState.Partial, $"{list} : {item} est {state}, {(left.Contains(item) ? "là" : "retiré")}");
            }
        }
    }

    [Theory]
    [InlineData("/a|!/a/b", "/a", LinuxPathState.Partial)]
    [InlineData("/a|!/a/b", "/a/b/c", LinuxPathState.Kept)]
    [InlineData("/a|!/a/b", "/a/x", LinuxPathState.Removed)]
    [InlineData("/a/b", "/a", LinuxPathState.Partial)]
    [InlineData("/a/b", "/ab", LinuxPathState.Unchanged)]
    [InlineData("!/a", "/a", LinuxPathState.Unchanged)]
    [InlineData("/a/*/c", "/a/b", LinuxPathState.Partial)]
    [InlineData("/A", "/a", LinuxPathState.Unchanged)]
    public void State_of_an_item(string list, string path, LinuxPathState expected) =>
        Assert.Equal(expected, new LinuxPathRules(list.Split('|')).Evaluate(path).State);

    [Fact]
    public void Choices_of_the_page_keep_the_list_short()
    {
        var lines = new List<string> { "/a/b/c", "/doc" };
        Assert.True(LinuxPathRules.Remove(lines, "/a"));
        Assert.Equal(["/doc", "/a"], lines);
        Assert.False(LinuxPathRules.Remove(lines, "/a"));
        Assert.True(LinuxPathRules.Keep(lines, "/a/b"));
        Assert.Equal(["/doc", "/a", "!/a/b"], lines);
        Assert.True(LinuxPathRules.Remove(lines, "/a/b"));
        Assert.Equal(["/doc", "/a"], lines);
        Assert.True(LinuxPathRules.Restore(lines, "/a/b"));
        Assert.Equal(["/doc", "/a", "!/a/b"], lines);
        Assert.True(LinuxPathRules.Restore(lines, "/a"));
        Assert.Equal(["/doc"], lines);
    }

    [Fact]
    public void Essential_paths_are_found_through_patterns()
    {
        Assert.Equal("/bin", LinuxEssentialPaths.Hit(["/*"], 0));
        Assert.Equal("/usr/bin/bash", LinuxEssentialPaths.Hit(["/usr/bin/ba*"], 0));
        Assert.Null(LinuxEssentialPaths.Hit(["/usr/share/doc"], 0));
        Assert.Null(LinuxEssentialPaths.Hit(["/usr/bin/bash", "!/usr/bin/bash"], 0));
        Assert.True(LinuxEssentialPaths.Contains("/etc"));
        Assert.False(LinuxEssentialPaths.Contains("/etc/motd"));
    }
}
