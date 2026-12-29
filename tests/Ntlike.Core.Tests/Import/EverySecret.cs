using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Import;

/// <summary>Preset complet qui a un secret de chaque sorte.</summary>
internal static class EverySecret
{
    public const string Variable = "NTLIKE_TEST_SECRET";

    /// <summary>Un secret de chaque sorte : champs de secret, valeurs marquées, clés de produit, mots de passe dans un texte.</summary>
    public static (Core.Presets.Preset Preset, IReadOnlyList<string> Secrets) Preset()
    {
        var preset = PresetFiller.Full();
        var secrets = new List<string> { "valeur-de-la-variable" };
        foreach (var (i, found) in PresetSecrets.Find(preset).Index())
        {
            var value = $"Mot2passe-{i:000}é&";
            (found.Secret.Storage, found.Secret.Data) = i % 3 == 2 ? (SecretStorage.Protected, value) : (SecretStorage.Plain, value);
            secrets.Add(value);
        }

        preset.Domain.Password = SecretValue.FromEnvironment(Variable);
        preset.Registry.Operations.Add(new() { Key = @"HKLM\SOFTWARE\A", Name = "Licence", Type = RegistryValueType.String, Data = "Marque-1!", Sensitive = true });
        preset.Registry.Operations.Add(new() { Key = @"HKLM\SOFTWARE\A", Name = "DefaultPassword", Type = RegistryValueType.String, Data = "Marque-2!" });
        preset.Additions.EnvironmentVariables.Add(new() { Name = "API_TOKEN", Value = "Marque-3!" });
        preset.PostSetup.Scripts.Add(new() { Name = "Inscription", Content = "inscrire Marque-4!", Arguments = "Marque-5!", ContainsSecret = true });
        preset.PostSetup.Scripts.Add(new() { Name = "Compte", Content = "net user martin Marque-6! /add" });
        preset.Unattend.Fragments.Add(new() { Name = "A", Xml = "<component name=\"A\"><AutoLogon><Password><Value>Marque-7!</Value></Password></AutoLogon></component>" });
        preset.Unattend.ProductKey = "ABCDE-FGHIJ-KLMNO-PQRST-UVWXY";
        secrets.AddRange(["Marque-1!", "Marque-2!", "Marque-3!", "inscrire Marque-4!", "Marque-4!", "Marque-5!", "Marque-6!", "Marque-7!", preset.Unattend.ProductKey]);
        return (preset, secrets);
    }
}
