using Spectre.Console;
using Spectre.Console.Rendering;
using Spectre.Console.Testing;

namespace Ntlike.Cli.Tests.TestSupport;

/// <summary>
/// Console interactive devant laquelle l'utilisateur ne tape rien et presse Ctrl+C : l'attente d'une touche appelle
/// <paramref name="interrupt"/>, puis dure jusqu'à l'annulation.
/// </summary>
internal sealed class InterruptedConsole(TestConsole inner, Action interrupt) : IAnsiConsole, IAnsiConsoleInput
{
    /// <summary>Une saisie a été commencée.</summary>
    public bool Asked { get; private set; }

    public Profile Profile => inner.Profile;

    public IAnsiConsoleCursor Cursor => inner.Cursor;

    public IAnsiConsoleInput Input => this;

    public IExclusivityMode ExclusivityMode => inner.ExclusivityMode;

    public RenderPipeline Pipeline => inner.Pipeline;

    public void Clear(bool home) => inner.Clear(home);

    public void Write(IRenderable renderable) => inner.Write(renderable);

    public void WriteAnsi(Action<AnsiWriter> action) => inner.WriteAnsi(action);

    public bool IsKeyAvailable() => false;

    public ConsoleKeyInfo? ReadKey(bool intercept) => throw new InvalidOperationException("Cette lecture ne peut pas être interrompue.");

    public async Task<ConsoleKeyInfo?> ReadKeyAsync(bool intercept, CancellationToken cancellationToken)
    {
        Asked = true;
        interrupt();
        await Task.Delay(TimeSpan.FromSeconds(20), cancellationToken);
        throw new InvalidOperationException("La saisie n'a pas été interrompue.");
    }
}
