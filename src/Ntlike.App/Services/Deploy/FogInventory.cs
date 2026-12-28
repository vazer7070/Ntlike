using System.Text.Json;
using Ntlike.Core.Deployment.Fog;

namespace Ntlike.App.Services.Deploy;

/// <summary>Lecture des inventaires matériels de FOG, que le client de l'API ne modélise pas.</summary>
internal static class FogInventory
{
    /// <summary>Modèle (<c>sysproduct</c>) de chaque hôte inventorié.</summary>
    /// <param name="disks">Reçoit le modèle et le numéro de série du disque de chaque hôte ; FOG n'en inventorie qu'un.</param>
    public static async Task<IReadOnlyDictionary<int, string>> ReadModelsAsync(
        FogApiClient client,
        CancellationToken cancellationToken,
        IDictionary<int, (string? Model, string? Serial)>? disks = null)
    {
        var rows = await client.ListAllAsync<Row>(FogClasses.Inventory, null, cancellationToken).ConfigureAwait(true);
        foreach (var row in disks is null ? [] : rows)
        {
            if (Number(row.Extra, "hostID") is { } host)
            {
                disks![host] = (Text(row.Extra, "hdmodel"), Text(row.Extra, "hdserial"));
            }
        }

        var models = new Dictionary<int, string>();
        foreach (var row in rows)
        {
            if (Text(row.Extra, "sysproduct") is { Length: > 0 } model && Number(row.Extra, "hostID") is { } host)
            {
                models[host] = model;
            }
        }

        return models;
    }

    public static string? Text(IReadOnlyDictionary<string, JsonElement>? values, string name) =>
        values is not null && values.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;

    public static int? Number(IReadOnlyDictionary<string, JsonElement>? values, string name)
    {
        if (values is null || !values.TryGetValue(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var number) => number,
            _ => null,
        };
    }

    /// <summary>Date du serveur, en heure locale ; null si elle est absente ou vide (<c>0000-00-00</c>).</summary>
    public static DateTimeOffset? Date(IReadOnlyDictionary<string, JsonElement>? values, string name) =>
        Text(values, name) is { Length: > 0 } text
        && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var date)
        && date.Year > 2000
            ? date.ToLocalTime()
            : null;

    private sealed class Row : FogEntity;
}
