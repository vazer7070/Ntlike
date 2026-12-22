using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Ntlike.Gui.Infrastructure;

/// <summary>
/// Glisser-déposer de fichiers depuis l'Explorateur dans NTLike élevé.
/// </summary>
/// <remarks>
/// <para>
/// NTLike s'exécute toujours en administrateur, l'Explorateur non : Windows interdit alors le glisser-déposer OLE, le seul que WPF
/// connaisse (isolation des privilèges de l'interface, UIPI). L'ancien message <c>WM_DROPFILES</c> reste possible si la fenêtre
/// l'autorise explicitement et n'est plus une cible OLE. Il est reçu ici, puis transformé en événements WPF habituels
/// (<see cref="DragDrop.PreviewDropEvent"/> et <see cref="DragDrop.DropEvent"/>) : les pages n'ont rien à prévoir.
/// </para>
/// <para>
/// Différence avec le glisser-déposer normal : aucun événement pendant le survol (<c>DragOver</c>), l'Explorateur montre donc le
/// curseur « copier » sur toute la fenêtre. Un dépôt où aucun élément n'a <see cref="UIElement.AllowDrop"/> est ignoré.
/// </para>
/// <para>
/// Un programme non élevé de la même session peut ainsi envoyer des chemins à NTLike. Les pages traitent un dépôt comme un choix de
/// l'utilisateur : elles affichent les chemins et lisent les fichiers, elles n'exécutent rien.
/// </para>
/// </remarks>
public static class ElevatedFileDrop
{
    private const int WmCopyGlobalData = 0x0049;
    private const int WmCopyData = 0x004A;
    private const int WmDropFiles = 0x0233;
    private const uint AllowMessage = 1;
    private const uint CountFiles = 0xFFFFFFFF;

    private const int TokenElevationType = 18;
    private const int ElevationTypeFull = 2;

    /// <summary>Constructeur interne de WPF ; null si une version future de .NET le modifie.</summary>
    private static readonly ConstructorInfo? EventConstructor = typeof(DragEventArgs).GetConstructor(
        BindingFlags.Instance | BindingFlags.NonPublic,
        [typeof(IDataObject), typeof(DragDropKeyStates), typeof(DragDropEffects), typeof(DependencyObject), typeof(Point)]);

    /// <summary>
    /// Vrai si le processus est élevé par le contrôle de compte d'utilisateur : l'Explorateur a alors moins de droits que lui. Sans UAC,
    /// les deux ont les mêmes droits et le glisser-déposer normal fonctionne.
    /// </summary>
    public static bool IsNeeded()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
            return GetTokenInformation(identity.AccessToken, TokenElevationType, out var type, sizeof(int), out _) && type == ElevationTypeFull;
        }
        catch (Exception ex) when (ex is SecurityException or Win32Exception or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Active la réception des fichiers sur une fenêtre dont le handle existe (<see cref="Window.SourceInitialized"/>).</summary>
    /// <returns>Faux si rien n'a été modifié : le glisser-déposer normal reste en place.</returns>
    public static bool Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var handle = new WindowInteropHelper(window).Handle;
        if (EventConstructor is null || handle == IntPtr.Zero || HwndSource.FromHwnd(handle) is not { } source)
        {
            return false;
        }

        // Une cible OLE a priorité sur WM_DROPFILES : elle doit disparaître pour que l'Explorateur envoie le message.
        _ = RevokeDragDrop(handle);
        foreach (var message in new uint[] { WmDropFiles, WmCopyData, WmCopyGlobalData })
        {
            _ = ChangeWindowMessageFilterEx(handle, message, AllowMessage, IntPtr.Zero);
        }

        source.AddHook((IntPtr _, int message, IntPtr drop, IntPtr _, ref bool handled) =>
        {
            if (message == WmDropFiles)
            {
                handled = true;
                var (files, point) = Read(drop);
                if (files.Length > 0 && IsWindowEnabled(handle))
                {
                    // Le traitement (qui peut ouvrir une boîte de dialogue) commence une fois le message rendu à Windows.
                    window.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Raise(window, source, files, point));
                }
            }

            return IntPtr.Zero;
        });
        DragAcceptFiles(handle, accept: true);
        return true;
    }

    /// <summary>Chemins et position (pixels, zone cliente) d'un dépôt ; libère <paramref name="drop"/>.</summary>
    private static (string[] Files, Point Point) Read(IntPtr drop)
    {
        try
        {
            var files = new List<string>();
            var count = DragQueryFile(drop, CountFiles, null, 0);
            for (uint i = 0; i < count; i++)
            {
                var length = DragQueryFile(drop, i, null, 0);
                var buffer = new char[length + 1];
                var copied = DragQueryFile(drop, i, buffer, (uint)buffer.Length);
                if (copied > 0)
                {
                    files.Add(new string(buffer, 0, (int)copied));
                }
            }

            _ = DragQueryPoint(drop, out var point);
            return ([.. files], new Point(point.X, point.Y));
        }
        finally
        {
            DragFinish(drop);
        }
    }

    /// <summary>Même suite d'événements que WPF pour un dépôt OLE : « Preview » vers le bas, puis « Drop » vers le haut.</summary>
    private static void Raise(Window window, HwndSource source, string[] files, Point clientPixels)
    {
        if (source.IsDisposed || source.CompositionTarget is not { } target)
        {
            return;
        }

        var position = target.TransformFromDevice.Transform(clientPixels);
        if (window.InputHitTest(position) is not UIElement { AllowDrop: true } element)
        {
            return;
        }

        var arguments = (DragEventArgs)EventConstructor!.Invoke(
        [
            new DataObject(DataFormats.FileDrop, files),
            DragDropKeyStates.None,
            DragDropEffects.Copy,
            element,
            window.TranslatePoint(position, element),
        ]);
        arguments.RoutedEvent = DragDrop.PreviewDropEvent;
        element.RaiseEvent(arguments);
        if (!arguments.Handled)
        {
            arguments.RoutedEvent = DragDrop.DropEvent;
            element.RaiseEvent(arguments);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFile(IntPtr drop, uint index, [Out] char[]? buffer, uint length);

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DragQueryPoint(IntPtr drop, out NativePoint point);

    [DllImport("shell32.dll")]
    private static extern void DragFinish(IntPtr drop);

    [DllImport("shell32.dll")]
    private static extern void DragAcceptFiles(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool accept);

    [DllImport("ole32.dll")]
    private static extern int RevokeDragDrop(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(IntPtr window, uint message, uint action, IntPtr changeInfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr window);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeHandle token, int informationClass, out int information, int length, out int returnedLength);
}
