using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Ntlike.Core.Utilities;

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

    private readonly Dictionary<string, string> _asked = new(StringComparer.Ordinal);

    /// <param name="request">Appel de l'outil.</param>
    /// <param name="question">Ce qui va être fait, et ce qui sera perdu.</param>
    /// <param name="arguments">Commande équivalente, sans <c>ntlike</c> : la question en montre chaque option, et une longue valeur par ses bouts.</param>
    /// <param name="state">Ce que la personne a sous les yeux : s'il change avant sa réponse, elle est redemandée.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="ConsentException">Pas d'accord.</exception>
    public async Task EnsureAsync(RequestContext<CallToolRequestParams> request, string question, IReadOnlyList<string> arguments, string state, CancellationToken cancellationToken)
    {
        var command = CommandLine.Join(["ntlike", .. arguments]);
        question = output.CleanQuestion(question + "\n" + CommandLine.Join(["ntlike", .. arguments.Select(Shown)]));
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

    /// <summary>Le nom de l'option reste entier ; rien d'une valeur ne passe à la ligne.</summary>
    private string Shown(string argument)
    {
        var end = argument.StartsWith("--", StringComparison.Ordinal) ? argument.IndexOf('=') + 1 : 0;
        return argument[..end] + output.Show(argument[end..]);
    }

    private static void Check(ElicitResult? answer, string command)
    {
        if (answer?.IsAccepted != true)
        {
            throw new ConsentException($"La personne n'a pas donné son accord ; rien n'a été fait. Commande équivalente : {command}");
        }
    }
}
