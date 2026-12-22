using System.Security.Cryptography;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.PostSetup;

public class SecretFieldViewModelTests
{
    private SecretValue? _secret;
    private int _changes;

    [Fact]
    public void PasswordIsEncryptedAtOnce()
    {
        var field = Create(new Protector());
        Assert.Equal(SecretMode.None, field.Mode);

        field.Mode = SecretMode.Protected;
        Assert.Null(_secret);
        Assert.Equal("À indiquer.", field.Issue?.Message);
        field.Password = "sésame";

        Assert.Equal((SecretStorage.Protected, "test", "emasés"), (_secret!.Storage, _secret.Protector, _secret.Data));
        Assert.Null(field.Issue);
        Assert.Equal(1, _changes);

        // Le mot de passe n'est jamais relu.
        field.Reload();
        Assert.Equal(string.Empty, field.Password);
        Assert.True(field.IsStored);
        Assert.Equal(SecretMode.Protected, field.Mode);

        // Changer d'origine sans rien saisir garde la valeur enregistrée.
        field.Mode = SecretMode.Plain;
        Assert.Equal(SecretStorage.Protected, _secret.Storage);
        field.Password = "a";
        Assert.Equal((SecretStorage.Plain, "a"), (_secret.Storage, _secret.Data));

        field.Mode = SecretMode.None;
        Assert.Null(_secret);
        Assert.Equal(string.Empty, field.Password);
    }

    [Fact]
    public void PromptAndEnvironmentNeedNoProtector()
    {
        var field = Create();
        Assert.DoesNotContain(field.Modes, m => m.Value == SecretMode.Protected);

        field.Mode = SecretMode.Prompt;
        Assert.Equal(SecretStorage.Prompt, _secret!.Storage);
        field.Text = "Licence";
        Assert.Equal("Licence", _secret.Data);

        field.Mode = SecretMode.Environment;
        Assert.Equal(string.Empty, field.Text);
        field.Text = " NTL_LICENCE ";
        Assert.Equal((SecretStorage.Environment, "NTL_LICENCE"), (_secret.Storage, _secret.Data));
    }

    [Fact]
    public void ValueOfAnotherComputerIsKept()
    {
        _secret = SecretValue.FromProtected("dpapi-user", "AAAA");
        var field = Create();

        Assert.Contains(field.Modes, m => m.Value == SecretMode.Protected);
        Assert.True(field.IsStored);
        field.Password = "x";
        Assert.Equal("AAAA", _secret.Data);
        Assert.Equal("Chiffrement indisponible sur cet ordinateur.", field.Issue?.Message);
    }

    [Fact]
    public void EncryptionFailureIsShown()
    {
        var field = Create(new Protector { Fails = true });
        field.Mode = SecretMode.Protected;
        field.Password = "secret";

        Assert.Null(_secret);
        Assert.Equal("Chiffrement impossible.", field.Issue?.Message);
        Assert.DoesNotContain("secret", field.Issue?.Detail);
    }

    private SecretFieldViewModel Create(params ISecretProtector[] protectors) =>
        new("Arguments secrets", () => _secret, v => _secret = v, protectors, () => _changes++);

    private sealed class Protector : ISecretProtector
    {
        public bool Fails { get; init; }

        public string Id => "test";

        public bool IsAvailable => true;

        public string Protect(string plainText) => Fails ? throw new CryptographicException("Clé absente.") : new(plainText.Reverse().ToArray());

        public string Unprotect(string payload) => Protect(payload);
    }
}
