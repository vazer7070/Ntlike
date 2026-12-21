using System.Text;
using System.Xml.Linq;
using Ntlike.Core.Planning;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Unattend;

/// <summary>
/// Fichier de réponses généré : texte, octets exacts, présence de secrets et problèmes détectés.
/// Le contenu est de l'ASCII pur (les caractères non ASCII sont écrits en références de caractères <c>&amp;#xE9;</c>)
/// derrière la déclaration <c>encoding="utf-8"</c>, avec des fins de ligne CRLF : les octets sont identiques en ASCII et
/// en UTF-8 sans BOM.
/// </summary>
public sealed class UnattendDocument
{
    /// <summary>
    /// Encodage utilisé par les planificateurs pour écrire le fichier (<see cref="WriteTextFileAction.Encoding"/>) :
    /// UTF-8 sans BOM, qui reproduit exactement <see cref="GetBytes"/> puisque le texte est ASCII.
    /// </summary>
    public const TextFileEncoding FileEncoding = TextFileEncoding.Utf8;

    private readonly byte[] _bytes;

    internal UnattendDocument(
        UnattendScenario scenario,
        byte[] bytes,
        bool containsSecrets,
        IReadOnlyList<string> passes,
        IReadOnlyList<ValidationIssue> issues)
    {
        Scenario = scenario;
        _bytes = bytes;
        Text = Encoding.ASCII.GetString(bytes);
        ContainsSecrets = containsSecrets;
        Passes = passes;
        Issues = issues;
    }

    public UnattendScenario Scenario { get; }

    /// <summary>Contenu XML (ASCII, CRLF).</summary>
    public string Text { get; }

    /// <summary>
    /// Le fichier contient au moins un secret (mot de passe, même masqué, clé de produit fournie, blob de jonction) :
    /// l'écrire avec <c>Sensitive = true</c> et le supprimer du poste après l'installation.
    /// </summary>
    public bool ContainsSecrets { get; }

    /// <summary>Passes présentes, dans l'ordre d'exécution (ex. <c>windowsPE</c>, <c>specialize</c>, <c>oobeSystem</c>).</summary>
    public IReadOnlyList<string> Passes { get; }

    /// <summary>Problèmes détectés (codes <c>NTL-UNATT-*</c>, <c>NTL-DOM-*</c>, <c>NTL-SECRET-001</c>).</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; }

    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);

    /// <summary>Octets exacts du fichier (copie).</summary>
    public byte[] GetBytes() => (byte[])_bytes.Clone();

    /// <summary>Document XML analysé (lecture et tests).</summary>
    public XDocument ToXDocument() => XDocument.Parse(Text);

    /// <summary>Résumé sans le contenu (qui peut contenir des secrets).</summary>
    public override string ToString() => $"Fichier de réponses {Scenario} ({string.Join(", ", Passes)})";
}
