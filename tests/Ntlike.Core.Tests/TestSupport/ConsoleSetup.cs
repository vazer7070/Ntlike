using System.Runtime.CompilerServices;
using System.Text;

namespace Ntlike.Core.Tests;

/// <summary>
/// Console Windows des tests en UTF-8 : les programmes lancés la partagent et leurs accents seraient sinon écrits dans la page de
/// code de l'ordinateur, tant qu'aucun script d'essai ne l'a changée.
/// </summary>
internal static class ConsoleSetup
{
#pragma warning disable CA2255 // Réservé aux applications : l'assembly de tests en tient lieu.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void UseUtf8()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch (IOException)
        {
            // Aucune console.
        }
    }
}
