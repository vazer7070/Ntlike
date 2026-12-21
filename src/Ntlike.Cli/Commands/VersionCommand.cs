using System.Runtime.InteropServices;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands;

internal sealed class VersionCommand(IAnsiConsole console) : Command
{
    public override int Execute(CommandContext context, CancellationToken cancellationToken)
    {
        var table = new Table().Border(TableBorder.Rounded).HideHeaders();
        table.AddColumn("Clé");
        table.AddColumn("Valeur");
        table.AddRow("NTLike", Markup.Escape(AppInfo.Version));
        table.AddRow(".NET", Markup.Escape(RuntimeInformation.FrameworkDescription));
        table.AddRow("Système", Markup.Escape(RuntimeInformation.OSDescription));
        table.AddRow("Architecture", Markup.Escape(RuntimeInformation.OSArchitecture.ToString()));
        console.Write(table);
        return ExitCodes.Success;
    }
}
