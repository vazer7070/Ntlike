using System.Diagnostics;

namespace Ntlike.Tests.Shared;

/// <summary>Programmes lancés par les essais, jamais attendus sans limite : un seul essai bloqué arrêterait toute la série.</summary>
internal static class TestProgram
{
    /// <summary>Lance le programme, lui donne <paramref name="input"/> puis ferme son entrée, et rend ce qu'il dit.</summary>
    public static (int Code, string Output, string Error) Run(ProcessStartInfo start, string? input = null, int seconds = 120)
    {
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.RedirectStandardInput = input is not null;
        start.UseShellExecute = false;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Impossible de lancer " + start.FileName + ".");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (input is not null)
        {
            process.StandardInput.Write(input);
            process.StandardInput.Close();
        }

        End(process, seconds, output, error);
        return (process.ExitCode, output.Result, error.Result);
    }

    /// <summary>Attend la fin du programme, puis celle de ses sorties, qu'un programme lancé par lui peut garder ouvertes.</summary>
    public static void End(Process process, int seconds, params Task<string>[] outputs)
    {
        var name = Path.GetFileName(process.StartInfo.FileName);
        if (!process.WaitForExit(seconds * 1000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{name} ne finit pas après {seconds} s{Said(outputs)}");
        }

        if (!Task.WaitAll(outputs, 30_000))
        {
            throw new TimeoutException($"{name} a fini (code {process.ExitCode}), mais un programme qu'il a lancé garde sa sortie ouverte{Said(outputs)}");
        }
    }

    private static string Said(Task<string>[] outputs) =>
        Task.WaitAll(outputs, 5_000) ? " :" + Environment.NewLine + string.Concat(outputs.Select(o => o.Result)) : ".";
}
