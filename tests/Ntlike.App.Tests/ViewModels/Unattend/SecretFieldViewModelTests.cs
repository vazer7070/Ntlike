using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.Unattend;

public class SecretFieldViewModelTests
{
    private SecretValue? _secret;
    private int _changes;

    [Fact]
    public void Une_saisie_est_chiffree()
    {
        var field = Create();
        Assert.True(field.ShowPassword);

        field.Password = "Secret-123";

        Assert.Equal((SecretStorage.Protected, "test", "321-terceS"), (_secret!.Storage, _secret.Protector, _secret.Data));
        Assert.Equal(SecretKind.Protected, field.Kind);
        Assert.Equal(1, _changes);
        field.Password = string.Empty;
        Assert.Null(_secret);
    }

    [Fact]
    public void Un_mot_de_passe_enregistre_n_est_jamais_relu()
    {
        _secret = SecretValue.FromPlain("Secret-123");
        var field = Create();

        Assert.Equal(string.Empty, field.Password);
        Assert.True(field.IsStored);
        Assert.Equal(SecretKind.Plain, field.Kind);
        field.Reload();
        Assert.Equal(0, _changes);
    }

    [Fact]
    public void Sans_chiffrement_rien_n_est_ecrit_en_clair_sans_le_demander()
    {
        var field = Create(canProtect: false);
        Assert.False(field.ShowPassword);
        Assert.DoesNotContain(field.Kinds, k => k.Value == SecretKind.Protected);

        field.Password = "Secret-123";
        Assert.Equal(SecretStorage.Prompt, _secret?.Storage);

        field.Kind = SecretKind.Plain;
        Assert.True(field.ShowPassword);
        field.Password = "Secret-123";
        Assert.Equal((SecretStorage.Plain, "Secret-123"), (_secret!.Storage, _secret.Data));
    }

    [Fact]
    public void Les_autres_facons_de_conserver()
    {
        var field = Create();
        field.Kind = SecretKind.Prompt;
        Assert.Equal(SecretStorage.Prompt, _secret?.Storage);
        Assert.False(field.ShowPassword);

        field.Kind = SecretKind.Environment;
        Assert.True(field.ShowVariable);
        field.Variable = "MDP_ATELIER";
        Assert.Equal((SecretStorage.Environment, "MDP_ATELIER"), (_secret!.Storage, _secret.Data));

        field.Kind = SecretKind.None;
        Assert.Null(_secret);
    }

    [Fact]
    public void Passer_en_clair_reprend_la_saisie()
    {
        var field = Create();
        field.Password = "Secret-123";
        field.Kind = SecretKind.Plain;
        Assert.Equal((SecretStorage.Plain, "Secret-123"), (_secret!.Storage, _secret.Data));
    }

    private SecretFieldViewModel Create(bool canProtect = true) =>
        new("Mot de passe", new SecretStore([new ReversingProtector(canProtect)]), () => _secret, v => _secret = v, () => _changes++);
}
