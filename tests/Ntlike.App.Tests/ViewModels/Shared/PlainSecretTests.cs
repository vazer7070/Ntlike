using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Security;
using DesktopStore = Ntlike.App.Services.Desktop.SecretStore;
using PostSetupField = Ntlike.App.ViewModels.PostSetup.SecretFieldViewModel;
using UnattendStore = Ntlike.App.Services.Unattend.SecretStore;

namespace Ntlike.App.Tests.ViewModels.Shared;

/// <summary>Secret enregistré en clair pour lequel « Chiffré » est choisi, dans chaque champ de secret.</summary>
public class PlainSecretTests
{
    private readonly ISecretProtector[] _protectors = [new FakeSecretProtector()];
    private SecretValue? _secret = SecretValue.FromPlain("secret");
    private int _changes;

    public static TheoryData<string> Fields => ["FOG", "WDS", "Réponses", "Réseau", "Post-installation"];

    [Theory]
    [MemberData(nameof(Fields))]
    public void ChoosingEncryption_EncryptsTheStoredValueAtOnce(string field)
    {
        var secret = Create(field);
        Assert.True(IsStored(secret));

        Choose(secret, "Protected");

        Assert.Equal((SecretStorage.Protected, new FakeSecretProtector().Protect("secret")), (_secret!.Storage, _secret.Data));
        Assert.Equal(1, _changes);
        Assert.True(IsStored(secret));

        // L'inverse demande la valeur : un secret chiffré n'est pas relu, et le champ ne se dit pas enregistré en clair.
        Choose(secret, "Plain");
        Assert.Equal(SecretStorage.Protected, _secret.Storage);
        Assert.False(IsStored(secret));
    }

    [Theory]
    [MemberData(nameof(Fields))]
    public void WithoutEncryption_TheFieldDoesNotClaimIt(string field)
    {
        var secret = Create(field, canProtect: false);
        Choose(secret, "Protected");

        Assert.Equal((SecretStorage.Plain, "secret"), (_secret!.Storage, _secret.Data));
        Assert.False(IsStored(secret));
    }

    private ObservableObject Create(string field, bool canProtect = true)
    {
        var protectors = canProtect ? _protectors : [];
        return field switch
        {
            "FOG" => new FogSecretFieldViewModel("Jeton", protectors, () => _secret, v => _secret = v, () => _changes++),
            "WDS" => new WdsSecretFieldViewModel("Mot de passe", protectors, () => _secret, v => _secret = v, () => _changes++),
            "Réponses" => new SecretFieldViewModel("Mot de passe", new UnattendStore(protectors), () => _secret, v => _secret = v, () => _changes++),
            "Réseau" => new SecretInputViewModel("Clé", new DesktopStore(protectors), () => _secret, v => _secret = v, () => _changes++),
            _ => new PostSetupField("Arguments secrets", () => _secret, v => _secret = v, protectors, () => _changes++),
        };
    }

    private static bool IsStored(ObservableObject field) => (bool)field.GetType().GetProperty("IsStored")!.GetValue(field)!;

    private static void Choose(ObservableObject field, string kind)
    {
        var property = field.GetType().GetProperties().Single(p => p.PropertyType.IsEnum && p.Name is "Kind" or "Keeping" or "Mode");
        property.SetValue(field, Enum.Parse(property.PropertyType, kind));
    }
}
