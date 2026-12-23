using System.Net;
using System.Net.Sockets;

namespace Ntlike.Core.Tests.TestSupport;

/// <summary>
/// Port libre pour un serveur lancé par un test. Il est choisi hors de la plage où le système prend les siens : aucune liaison d'un
/// autre test ne l'occupe avant que le serveur ne démarre.
/// </summary>
internal static class TestPorts
{
    public static int Free()
    {
        while (true)
        {
            var port = Random.Shared.Next(20_000, 32_000);
            try
            {
                using var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                return port;
            }
            catch (SocketException)
            {
                // Déjà pris : un autre.
            }
        }
    }
}
