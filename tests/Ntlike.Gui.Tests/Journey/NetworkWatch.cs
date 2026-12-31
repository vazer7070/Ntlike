using System.Diagnostics.Tracing;
using System.Net;

namespace Ntlike.Gui.Tests.Journey;

/// <summary>Adresses que le programme contacte ou cherche, relevées par les traces de .NET ; celles de cet ordinateur ne comptent pas.</summary>
internal sealed class NetworkWatch : EventListener
{
    // Statique : les sources sont annoncées par le constructeur de base, avant les champs.
    private static readonly HashSet<string> Contacts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Contacts depuis le dernier appel.</summary>
    public static IReadOnlyList<string> Take()
    {
        lock (Contacts)
        {
            var contacts = Contacts.Order(StringComparer.OrdinalIgnoreCase).ToList();
            Contacts.Clear();
            return contacts;
        }
    }

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (eventSource.Name is "System.Net.Http" or "System.Net.NameResolution" or "System.Net.Sockets")
        {
            EnableEvents(eventSource, EventLevel.Informational, EventKeywords.All);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        var contact = eventData.EventName switch
        {
            "RequestStart" => $"{eventData.Payload?[0]}://{eventData.Payload?[1]}",
            "ResolutionStart" => eventData.Payload?[0] as string,
            "ConnectStart" => eventData.Payload?[0] as string,
            _ => null,
        };
        if (contact is not null && !IsLocal(contact))
        {
            lock (Contacts)
            {
                Contacts.Add(contact);
            }
        }
    }

    /// <summary>Boucle locale et nom de cet ordinateur.</summary>
    private static bool IsLocal(string contact)
    {
        var host = contact.Contains("://", StringComparison.Ordinal) ? contact.Split("://")[1] : contact;
        return host.Length == 0 || host.StartsWith("Unix", StringComparison.Ordinal) || host.Contains("127.0.0.1", StringComparison.Ordinal) || host.Contains("::1", StringComparison.Ordinal)
            || host.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || host.Equals(Dns.GetHostName(), StringComparison.OrdinalIgnoreCase);
    }
}
