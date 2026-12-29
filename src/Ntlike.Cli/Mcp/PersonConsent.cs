using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ntlike.Cli.Mcp;

/// <summary>Action refusée par la personne, ou qu'elle doit lancer elle-même.</summary>
internal sealed class ConsentException(string message) : Exception(message);

/// <summary>
/// Demande l'accord de la personne, jamais de l'assistant : l'application montre la question et rend la réponse. Une application qui ne
/// sait pas demander n'obtient que la commande à lancer.
/// </summary>
/// <remarks>
/// Avec la version 2026-07-28 du protocole, la question part dans la réponse et l'appel revient avec l'accord : un jeton à usage unique
/// le lie à cette action et à ces paramètres.
/// </remarks>
internal sealed class PersonConsent(SafeOutput output)
{
    private const string Key = "accord";
    private const int MaxCommandLength = 1_000;

    private readonly Dictionary<string, string> _asked = new(StringComparer.Ordinal);

    /// <param name="request">Appel de l'outil.</param>
    /// <param name="question">Ce qui va être fait, et ce qui sera perdu.</param>
    /// <param name="command">Commande équivalente, pour une personne.</param>
    /// <param name="state">Ce que la personne a sous les yeux : s'il change avant sa réponse, elle est redemandée.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="ConsentException">Pas d'accord.</exception>
    public async Task EnsureAsync(RequestContext<CallToolRequestParams> request, string question, string command, string state, CancellationToken cancellationToken)
    {
        question = output.CleanQuestion(question + "\n" + (command.Length > MaxCommandLength ? command[..MaxCommandLength] + "…" : command));
        var parameters = request.Params ?? throw new ConsentException("Appel sans paramètres.");
        var action = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{parameters.Name}\n{string.Join('\n', (parameters.Arguments ?? new Dictionary<string, System.Text.Json.JsonElement>()).OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Key + "=" + a.Value.GetRawText()))}\n{question}\n{state}")));
        if (parameters.RequestState is { } token && parameters.InputResponses?.TryGetValue(Key, out var response) == true)
        {
            string? expected;
            lock (_asked)
            {
                _asked.Remove(token, out expected);
            }

            if (expected != action)
            {
                throw new ConsentException("Cet accord ne vaut pas pour cette action, ou elle a changé depuis ; rien n'a été fait.");
            }

            Check(response.Deserialize(InputResponse.ElicitResultJsonTypeInfo), command);
            return;
        }

        var server = request.Server;
        if (server.ClientCapabilities?.Elicitation is null)
        {
            throw new ConsentException($"Cette action demande l'accord de la personne, et cette application ne sait pas le demander. À lancer par la personne : {command}");
        }

        var elicitation = new ElicitRequestParams { Message = question, RequestedSchema = new ElicitRequestParams.RequestSchema { Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>() } };
        if (server.IsMrtrSupported)
        {
            var fresh = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            lock (_asked)
            {
                _asked[fresh] = action;
            }

            throw new InputRequiredException(new Dictionary<string, InputRequest> { [Key] = InputRequest.ForElicitation(elicitation) }, fresh);
        }

        Check(await server.ElicitAsync(elicitation, cancellationToken).ConfigureAwait(false), command);
    }

    private static void Check(ElicitResult? answer, string command)
    {
        if (answer?.IsAccepted != true)
        {
            throw new ConsentException($"La personne n'a pas donné son accord ; rien n'a été fait. Commande équivalente : {command}");
        }
    }
}
