using System.Text;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Import;

namespace Ntlike.App.Tests.Gui;

public class PageNameTests
{
    [Theory]
    [InlineData(PresetSystem.Windows)]
    [InlineData(PresetSystem.Linux)]
    public async Task Dump(PresetSystem system)
    {
        using var host = new TestHost();
        var preset = PresetFiller.Full();
        preset.System = system;
        var reader = await PageLabelReader.ReadAsync(host, preset);
        var sb = new StringBuilder();
        foreach (var l in reader.Labels) sb.AppendLine($"{l.Path}\t{l.Label}{(l.Unit is null ? "" : " [" + l.Unit + "]")}\t{l.Page}\t{l.Place}");
        File.WriteAllText($"/tmp/claude-0/s/422675918538/scratchpad/ntlite/tmp/noms/labels-{system}.tsv", sb.ToString());
        sb.Clear();
        foreach (var l in reader.Choices) sb.AppendLine($"{l.Value.GetType().Name}.{l.Value}\t{l.Label}\t{l.Page}\t{l.Place}");
        File.WriteAllText($"/tmp/claude-0/s/422675918538/scratchpad/ntlite/tmp/noms/choices-{system}.tsv", sb.ToString());
        sb.Clear();
        foreach (var l in reader.Unlinked) sb.AppendLine($"{l.Label}\t{l.Binding}\t{l.Reason}\t{l.Page}\t{l.Place}");
        File.WriteAllText($"/tmp/claude-0/s/422675918538/scratchpad/ntlite/tmp/noms/unlinked-{system}.tsv", sb.ToString());
    }
}
