using Ntlike.Core.Registry;

namespace Ntlike.Core.Tests.Registry;

/// <summary>Démasquage des paquets CBS (<c>Visibility</c> = 1, sous-clés <c>Owners</c> supprimées) dans une ruche montée.</summary>
public class CbsPackagesTests
{
    private const string Mount = @"HKLM\NTLIKE_SOFTWARE";
    private const string Packages = Mount + @"\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages";
    private const string Hidden = "Microsoft-Windows-Foundation-Package~31bf3856ad364e35~amd64~~10.0.26100.1";
    private const string Owned = "Microsoft-Windows-Hello-Face-Package~31bf3856ad364e35~amd64~~10.0.26100.1";
    private const string Visible = "Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.1742.1.10";

    [Fact]
    public void Packages_key_is_the_offline_translation_of_the_online_key()
    {
        Assert.Equal(Packages, CbsPackages.PackagesKey(Mount));
        Assert.Equal(OfflineRegistryTranslator.TranslateKey(RegistryPlanner.CbsPackagesKey).OfflineKey, CbsPackages.PackagesKey(OfflineHives.MountedRoot(OfflineHiveKind.Software)));
        Assert.Equal(Packages[@"HKLM\".Length..], CbsPackages.PackagesSubKey(@"HKEY_LOCAL_MACHINE\NTLIKE_SOFTWARE\"));
        Assert.Null(CbsPackages.MountKeyProblem(Mount));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("HKLM")]
    [InlineData(@"HKLM\SOFTWARE")]
    [InlineData(@"HKLM\NTLIKE_")]
    [InlineData(@"HKLM\NTLIKE_SOFTWARE\Microsoft")]
    [InlineData(@"HKCU\NTLIKE_SOFTWARE")]
    [InlineData("HKLM\\NTLIKE_SOFT\tWARE")]
    public void Only_the_root_of_a_mounted_hive_is_accepted(string? key)
    {
        Assert.Contains(@"racine d'une ruche chargée sous HKLM\NTLIKE_* attendue", CbsPackages.MountKeyProblem(key));
        Assert.Throws<ArgumentException>(() => CbsPackages.PackagesKey(key!));
        Assert.Throws<ArgumentException>(() => CbsPackages.PackagesSubKey(key!));
        Assert.Throws<ArgumentException>(() => CbsPackages.Unhide(Sample(), key!));
    }

    [Fact]
    public void Every_package_becomes_visible_and_loses_its_owners()
    {
        var registry = Sample();
        registry.Set(Mount + @"\Microsoft\Autre", "Visibility", RegistryValueType.DWord, "2");

        var result = ((IRegistryEditor)registry).UnhidePackages(Mount);

        Assert.Equal((3, 2, 1), (result.Packages, result.VisibilityChanged, result.OwnersRemoved));
        Assert.Empty(result.Failures);
        Assert.Null(result.Error);
        Assert.Equal("Paquets CBS examinés : 3 ; Visibility passée à 1 : 2 ; sous-clés Owners supprimées : 1.", result.Summary);
        Assert.All([Hidden, Owned, Visible], p => Assert.Equal(1u, registry.ReadDword(Packages + "\\" + p, "Visibility")));
        Assert.False(registry.KeyExists(Packages + "\\" + Owned + @"\Owners"));
        Assert.Equal(2u, registry.ReadDword(Mount + @"\Microsoft\Autre", "Visibility"));
        // Le paquet déjà conforme n'est pas réécrit.
        Assert.DoesNotContain(registry.Applied, o => o.Key.Contains(Visible, StringComparison.Ordinal));
        Assert.Equal(3, registry.Applied.Count);

        var again = CbsPackages.Unhide(registry, Mount);
        Assert.Equal((3, 0, 0), (again.Packages, again.VisibilityChanged, again.OwnersRemoved));
        Assert.Equal(3, registry.Applied.Count);
    }

    [Fact]
    public void A_missing_hive_or_an_empty_list_is_an_error()
    {
        var error = Assert.Throws<InvalidOperationException>(() => CbsPackages.Unhide(new InMemoryRegistryEditor(), Mount));
        Assert.Contains("Clé introuvable : " + Packages, error.Message);

        var empty = new InMemoryRegistryEditor();
        empty.Set(Packages, "Marqueur", RegistryValueType.DWord, "1");
        Assert.Equal("aucun paquet CBS trouvé dans la ruche SOFTWARE de l'image.", CbsPackages.Unhide(empty, Mount).Error);
    }

    [Fact]
    public void A_failing_package_does_not_stop_the_others()
    {
        var registry = new FailingEditor(Sample(), key => key.Contains(Owned, StringComparison.Ordinal));

        var result = CbsPackages.Unhide(registry, Mount);

        Assert.Equal((3, 1, 0), (result.Packages, result.VisibilityChanged, result.OwnersRemoved));
        Assert.Equal([Owned + " : accès refusé"], result.Failures);
        Assert.Null(result.Error);
    }

    [Fact]
    public void Failing_everywhere_is_an_error_and_verification_warnings_are_failures()
    {
        var all = CbsPackages.Unhide(new FailingEditor(Sample(visible: false), _ => true), Mount);
        Assert.Equal(all.Packages, all.Failures.Count);
        Assert.StartsWith("aucun paquet CBS n'a pu être modifié (premier échec : ", all.Error);
        Assert.Contains("accès refusé", all.Error);

        var unverified = CbsPackages.Unhide(new FailingEditor(Sample(), _ => false, warning: "Vérification : valeur absente."), Mount);
        Assert.Equal(0, unverified.VisibilityChanged);
        Assert.Equal(2, unverified.Failures.Count);
        Assert.All(unverified.Failures, f => Assert.EndsWith(" : Vérification : valeur absente.", f));
    }

    [Fact]
    public void Cancellation_stops_between_two_packages()
    {
        using var source = new CancellationTokenSource();
        var registry = new FailingEditor(Sample(), _ =>
        {
            source.Cancel();
            return false;
        });

        Assert.ThrowsAny<OperationCanceledException>(() => CbsPackages.Unhide(registry, Mount, source.Token));
        Assert.Equal(1, registry.Batches);
    }

    [Fact]
    public void An_editor_without_enumeration_explains_itself()
    {
        IRegistryEditor registry = new MinimalEditor();

        var error = Assert.Throws<NotSupportedException>(() => registry.UnhidePackages(Mount));
        Assert.Contains("MinimalEditor", error.Message);
        Assert.Contains("énumérer les sous-clés", error.Message);
    }

    [Fact]
    public void In_memory_parents_exist_and_direct_subkeys_are_listed_once()
    {
        var registry = Sample();

        Assert.True(registry.KeyExists(Packages));
        Assert.True(registry.KeyExists(Mount));
        Assert.False(registry.KeyExists(@"HKLM\NTLIKE_SOFT"));
        Assert.Equal([Hidden, Owned, Visible], registry.GetSubKeyNames(Packages).Order(StringComparer.Ordinal));
        Assert.Equal(["Owners"], registry.GetSubKeyNames(Packages + "\\" + Owned));
        Assert.Empty(registry.GetSubKeyNames(Packages + @"\Absent"));
    }

    private static InMemoryRegistryEditor Sample(bool visible = true)
    {
        var registry = new InMemoryRegistryEditor();
        registry.Set(Packages + "\\" + Hidden, "Visibility", RegistryValueType.DWord, "2");
        registry.Set(Packages + "\\" + Owned, "CurrentState", RegistryValueType.DWord, "0x70");
        registry.Set(Packages + "\\" + Owned + @"\Owners", "Microsoft-Windows-Client-Features-Package", RegistryValueType.DWord, "0x20070");
        registry.Set(Packages + "\\" + Owned + @"\Owners\Détail", "Valeur", RegistryValueType.String, "x");
        if (visible)
        {
            registry.Set(Packages + "\\" + Visible, "Visibility", RegistryValueType.DWord, "1");
        }

        return registry;
    }

    /// <summary>Refuse d'écrire dans les clés choisies, ou renvoie un avertissement de vérification sans rien écrire.</summary>
    private sealed class FailingEditor(InMemoryRegistryEditor inner, Func<string, bool> refuse, string? warning = null) : IRegistryEditor
    {
        public int Batches { get; private set; }

        public bool IsAvailable => true;

        public bool KeyExists(string key) => inner.KeyExists(key);

        public uint? ReadDword(string key, string name) => inner.ReadDword(key, name);

        public string? ReadString(string key, string name) => inner.ReadString(key, name);

        public IReadOnlyList<string> GetSubKeyNames(string key) => inner.GetSubKeyNames(key).Order(StringComparer.Ordinal).ToList();

        public IReadOnlyList<string> Apply(IReadOnlyList<RegistryOperation> operations, bool verify)
        {
            Assert.True(verify);
            Batches++;
            if (operations.Any(o => refuse(o.Key)))
            {
                throw new InvalidOperationException("accès refusé");
            }

            return warning is not null ? [warning] : inner.Apply(operations, verify);
        }
    }

    /// <summary>Éditeur limité aux membres obligatoires de l'interface.</summary>
    private sealed class MinimalEditor : IRegistryEditor
    {
        public bool IsAvailable => true;

        public bool KeyExists(string key) => true;

        public uint? ReadDword(string key, string name) => null;

        public string? ReadString(string key, string name) => null;

        public IReadOnlyList<string> Apply(IReadOnlyList<RegistryOperation> operations, bool verify) => [];
    }
}
