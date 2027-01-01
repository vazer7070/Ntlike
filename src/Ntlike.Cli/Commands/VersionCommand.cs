using System.Runtime.InteropServices;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands;

internal sealed class VersionCommand(IAnsiConsole console) : Command
{
    public override int Execute(CommandContext context, CancellationToken cancellationToken)
    {
        console.WriteFull(ConsoleOutput.CreatePropertyTable()
            .AddTextRow("NTLike", NtlikeVersion.Display(NtlikeVersion.Current))
            .AddTextRow(".NET", RuntimeInformation.FrameworkDescription)
            .AddTextRow("Système", RuntimeInformation.OSDescription)
            .AddTextRow("Architecture", RuntimeInformation.OSArchitecture.ToString()));
        return ExitCodes.Success;
    }
}
