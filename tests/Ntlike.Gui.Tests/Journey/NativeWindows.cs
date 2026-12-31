using System.Runtime.InteropServices;
using System.Text;

namespace Ntlike.Gui.Tests.Journey;

/// <summary>Boîtes de message de Windows et clavier.</summary>
internal static class NativeWindows
{
    private const uint WmCommand = 0x0111;
    private const uint SystemCommand = 0x0112;
    private const nint CloseCommand = 0xF060;
    private const uint KeyUp = 0x0002;
    private const byte ControlKey = 0x11;

    private delegate bool EnumProc(nint window, nint parameter);

    public static bool IsForeground(nint window) => GetForegroundWindow() == window;

    /// <summary>Tape Ctrl et une lettre, comme le clavier.</summary>
    public static void TypeWithControl(char letter)
    {
        var key = (byte)char.ToUpperInvariant(letter);
        keybd_event(ControlKey, 0, 0, 0);
        keybd_event(key, 0, 0, 0);
        keybd_event(key, 0, KeyUp, 0);
        keybd_event(ControlKey, 0, KeyUp, 0);
    }

    /// <summary>Clic sur la croix d'une fenêtre ; il est traité plus tard, comme le vrai.</summary>
    public static void Close(nint window) => PostMessage(window, SystemCommand, CloseCommand, 0);

    /// <summary>Boîtes de Windows (message, choix d'un fichier) ouvertes par ce processus, avec leur texte.</summary>
    public static IReadOnlyList<(nint Handle, string Text)> Dialogs()
    {
        var found = new List<(nint, string)>();
        EnumWindows((window, _) =>
        {
            if (GetWindowThreadProcessId(window, out var process) != 0 && process == Environment.ProcessId && IsWindowVisible(window) && ClassOf(window) == "#32770")
            {
                var texts = new List<string> { TextOf(window) };
                EnumChildWindows(window, (child, _) =>
                {
                    if (ClassOf(child) == "Static")
                    {
                        texts.Add(TextOf(child));
                    }

                    return true;
                }, 0);
                found.Add((window, string.Join(" — ", texts.Where(t => t.Length > 0)).ReplaceLineEndings(" ")));
            }

            return true;
        }, 0);
        return found;
    }

    /// <summary>Referme une boîte sans accepter : Non, sinon Annuler, sinon OK.</summary>
    public static void Dismiss(nint window)
    {
        foreach (var answer in new[] { 7, 2, 1 })
        {
            PostMessage(window, WmCommand, answer, 0);
        }
    }

    private static string ClassOf(nint window)
    {
        var name = new StringBuilder(64);
        return GetClassName(window, name, name.Capacity) > 0 ? name.ToString() : string.Empty;
    }

    private static string TextOf(nint window)
    {
        var text = new StringBuilder(2000);
        return GetWindowText(window, text, text.Capacity) > 0 ? text.ToString() : string.Empty;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint window, EnumProc callback, nint parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int size);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out int process);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);
}
