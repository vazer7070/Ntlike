using System.Buffers.Binary;
using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Inventory;
using Ntlike.Core.Inventory.Hives;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Tests.Inventory;

public sealed class RegistryHiveTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Theory]
    [InlineData("lh")]
    [InlineData("lf")]
    [InlineData("li")]
    [InlineData("ri")]
    public void SubKeys_AreReadFromEveryKindOfList(string kind)
    {
        var builder = new HiveBuilder();
        var parent = builder.Key("Microsoft");
        parent.ListKind = kind;
        foreach (var name in new[] { "Alpha", "Bravo", "Charlie", "Delta", "Echo" })
        {
            parent.Key(name).Set("Nom", name);
        }

        using var hive = Open(builder);
        var key = hive.OpenKey("microsoft")!;

        Assert.Equal(["Alpha", "Bravo", "Charlie", "Delta", "Echo"], key.EnumerateSubKeys().Select(k => k.Name));
        Assert.Equal(5, key.SubKeyCount);
        Assert.Equal("Echo", hive.OpenKey(@"\MICROSOFT\echo\")!.GetString("nom"));
        Assert.Equal(@"Microsoft\Echo", hive.OpenKey(@"microsoft\ECHO")!.Path);
        Assert.Null(hive.OpenKey(@"Microsoft\Foxtrot"));
        Assert.Equal(0, hive.DamagedCells);
        Assert.Equal(RegistryHiveState.Clean, hive.State);
    }

    [Fact]
    public void Values_OfEveryType_FollowTheConventionOfRegistryOperations()
    {
        var builder = new HiveBuilder();
        builder.Key("K")
            .Set(null, "défaut")
            .Set("Vide", string.Empty)
            .Set("Chemin", RegistryValueType.ExpandString, @"%SystemRoot%\System32")
            .Set("Liste", RegistryValueType.MultiString, "un\ndeux")
            .Set("Nombre", 4294967295)
            .Set("Long", RegistryValueType.QWord, "18446744073709551615")
            .Set("Octets", RegistryValueType.Binary, "01,ff,00")
            .Raw("Rien", 0, [])
            .Raw("Inconnu", 0x12345, [1, 2, 3, 4, 5])
            .Raw("DwordCourt", 4, [1, 2]);

        using var hive = Open(builder);
        var values = hive.OpenKey("K")!.GetValues().Select(v => v.ToOfflineValue()).ToDictionary(v => v.Name ?? "(défaut)");

        Assert.Equal((RegistryValueType.String, "défaut"), Pair("(défaut)"));
        Assert.Equal((RegistryValueType.String, string.Empty), Pair("Vide"));
        Assert.Equal((RegistryValueType.ExpandString, @"%SystemRoot%\System32"), Pair("Chemin"));
        Assert.Equal((RegistryValueType.MultiString, "un\ndeux"), Pair("Liste"));
        Assert.Equal((RegistryValueType.DWord, "4294967295"), Pair("Nombre"));
        Assert.Equal((RegistryValueType.QWord, "18446744073709551615"), Pair("Long"));
        Assert.Equal((RegistryValueType.Binary, "01,ff,00"), Pair("Octets"));
        Assert.Equal((RegistryValueType.None, string.Empty), Pair("Rien"));
        Assert.Equal((RegistryValueType.Binary, "01,02,03,04,05"), Pair("Inconnu"));
        Assert.Equal(0x12345, values["Inconnu"].RawType);
        Assert.Equal((RegistryValueType.Binary, "01,02"), Pair("DwordCourt"));
        Assert.Equal(["un", "deux"], hive.OpenKey("K")!.GetValue("liste")!.AsStrings());
        Assert.Null(hive.OpenKey("K")!.GetNumber("Chemin"));

        (RegistryValueType, string?) Pair(string name) => (values[name].Type, values[name].Data);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(16344)]
    [InlineData(16345)]
    [InlineData(100_000)]
    public void Data_OfAnySize_IsReadWhole(int size)
    {
        var data = Enumerable.Range(0, size).Select(i => (byte)(i * 7)).ToArray();
        var builder = new HiveBuilder();
        builder.Key("K").Raw("Données", 3, data);

        using var hive = Open(builder);
        var value = hive.OpenKey("K")!.GetValue("Données")!;

        Assert.Equal(size, value.Size);
        Assert.Equal(data, value.GetData());
    }

    [Fact]
    public void Names_OutsideAscii_AreReadInBothEncodings()
    {
        var builder = new HiveBuilder();
        builder.Root.Children.Add(new HiveNode("Clé étendue"));
        builder.Root.Children.Add(new HiveNode("Ключ") { WideName = true });

        using var hive = Open(builder);

        Assert.Equal(["Clé étendue", "Ключ"], hive.Root.EnumerateSubKeys().Select(k => k.Name));
        Assert.NotNull(hive.OpenKey("CLÉ ÉTENDUE"));
        Assert.NotNull(hive.OpenKey("ключ"));
    }

    [Fact]
    public void Key_GivesItsDateAndItsLinkFlag()
    {
        var builder = new HiveBuilder();
        builder.Key("Lien").IsLink = true;

        using var hive = Open(builder);

        Assert.True(hive.OpenKey("Lien")!.IsLink);
        Assert.Equal(new DateTimeOffset(2025, 9, 6, 7, 14, 0, TimeSpan.Zero), hive.OpenKey("Lien")!.LastWritten);
    }

    [Fact]
    public void KeyThatContainsItsOwnParent_DoesNotLoop()
    {
        var builder = new HiveBuilder();
        builder.Key(@"A\B\C");
        var file = builder.Build();
        // La liste de B désigne A au lieu de C.
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4096 + builder.ListCells[@"A\B"] + 8), builder.KeyCells["A"]);

        using var hive = RegistryHive.Open(_folder.Write("boucle", file));

        Assert.Equal(["A", @"A\B"], Walk(hive.Root).Select(k => k.Path));
        Assert.Equal(1, hive.DamagedCells);
    }

    [Fact]
    public void DamagedCell_IsSkippedAndCounted()
    {
        var builder = new HiveBuilder();
        builder.Key("Bonne").Set("V", 1);
        builder.Key("Abîmée").Set("V", 2);
        builder.Key("Suivante").Set("V", 3);
        var file = builder.Build();
        file[4096 + builder.KeyCells["Abîmée"] + 4] = (byte)'x';

        using var hive = RegistryHive.Open(_folder.Write("abimee", file));

        Assert.Equal(["Bonne", "Suivante"], hive.Root.EnumerateSubKeys().Select(k => k.Name));
        Assert.Equal(1, hive.DamagedCells);
        Assert.Equal(3u, hive.OpenKey("Suivante")!.GetNumber("V"));
    }

    [Fact]
    public void RandomDamage_NeverThrowsNorHangs()
    {
        var builder = new HiveBuilder();
        for (var i = 0; i < 12; i++)
        {
            builder.Key($@"Services\S{i}\Parameters").Set("Nom", $"Service {i}").Set("Start", 2).Raw("Gros", 3, new byte[17000 * (i % 2)]);
        }

        builder.Key("Services").ListKind = "ri";
        var original = builder.Build();
        var random = new Random(20261222);
        for (var run = 0; run < 400; run++)
        {
            var file = (byte[])original.Clone();
            for (var i = 0; i < 40; i++)
            {
                var position = 4096 + (random.Next((file.Length - 4096) / 4) * 4);
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(position), random.Next(3) switch
                {
                    0 => uint.MaxValue,
                    1 => (uint)random.Next(file.Length) & ~7u,
                    _ => (uint)random.NextInt64(uint.MaxValue),
                });
            }

            var path = _folder.Write("hasard", file);
            try
            {
                using var hive = RegistryHive.Open(path);
                foreach (var key in Walk(hive.Root).Take(5000))
                {
                    _ = key.GetValues().Select(v => v.ToOfflineValue()).ToList();
                }
            }
            catch (InvalidDataException)
            {
                // Racine détruite : seule erreur admise.
            }
        }
    }

    [Fact]
    public void TruncatedFile_OpensAndCountsWhatIsMissing()
    {
        var builder = new HiveBuilder();
        builder.Key("Début").Set("V", 1);
        builder.Key("Fin").Raw("Gros", 3, new byte[60_000]);

        using var hive = RegistryHive.Open(_folder.Write("coupee", builder.Build()[..(4096 + 8192)]));

        // La liste des clés de la racine est dans la partie perdue.
        Assert.Equal(2, hive.Root.SubKeyCount);
        Assert.Empty(hive.Root.EnumerateSubKeys());
        Assert.Equal(1, hive.DamagedCells);
    }

    [Theory]
    [InlineData("")]
    [InlineData("regf")]
    [InlineData("Ce fichier est un texte.")]
    public void OtherFile_IsRefused(string content) =>
        Assert.Throws<InvalidDataException>(() => RegistryHive.Open(_folder.Write("texte", content)));

    [Fact]
    public void RootOutsideTheFile_IsRefused()
    {
        var file = new HiveBuilder().Build();
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(36), 0x7FFFFFF8);
        HiveBuilder.FixChecksum(file);

        Assert.Throws<InvalidDataException>(() => RegistryHive.Open(_folder.Write("racine", file)));
    }

    [Fact]
    public void OpenHive_LeavesTheFileToOtherPrograms()
    {
        var builder = new HiveBuilder();
        builder.Key("A").Set("V", 1);
        var path = _folder.Write("partagee", builder.Build());

        using var hive = RegistryHive.Open(path);
        using (var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            Assert.True(writer.CanWrite);
        }

        Assert.Equal(1u, hive.OpenKey("A")!.GetNumber("V"));
    }

    [Fact]
    public void HiveNotClosed_WithoutLog_IsFlagged()
    {
        var builder = new HiveBuilder { PrimarySequence = 8 };
        builder.Key("A").Set("V", 1);

        using var hive = Open(builder);

        Assert.Equal(RegistryHiveState.Dirty, hive.State);
        Assert.Equal(1u, hive.OpenKey("A")!.GetNumber("V"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HiveNotClosed_TakesTheChangesOfItsLog(bool newFormat)
    {
        var (old, updated) = OldAndNew();
        var path = _folder.Write("SYSTEM", old);
        var pages = Enumerable.Range(0, (updated.Length - 4096) / 4096).ToList();
        _folder.Write("SYSTEM.LOG1", newFormat
            ? HiveBuilder.NewLog(updated, 7, pages)
            : HiveBuilder.OldLog(updated, 7, [.. Enumerable.Range(0, (updated.Length - 4096) / 512)]));

        using (var hive = RegistryHive.Open(path))
        {
            Assert.Equal(RegistryHiveState.Recovered, hive.State);
            Assert.Equal(4u, hive.OpenKey("Service")!.GetNumber("Start"));
            Assert.NotNull(hive.OpenKey("Ajoutée"));
        }

        Assert.Equal(old, File.ReadAllBytes(path));
    }

    [Fact]
    public void Logs_AreChainedBySequence_UntilTheFirstGap()
    {
        var (old, updated) = OldAndNew();
        var path = _folder.Write("SYSTEM", old);
        var pages = Enumerable.Range(0, (updated.Length - 4096) / 4096).ToList();
        // LOG2 porte l'entrée 7 (l'ancien contenu), LOG1 l'entrée 8 (le nouveau) : l'ordre des fichiers ne compte pas.
        _folder.Write("SYSTEM.LOG1", HiveBuilder.NewLog(updated, 8, pages));
        _folder.Write("SYSTEM.LOG2", HiveBuilder.NewLog(old, 7, pages));
        using (var hive = RegistryHive.Open(path))
        {
            Assert.Equal(4u, hive.OpenKey("Service")!.GetNumber("Start"));
        }

        _folder.Write("SYSTEM.LOG1", HiveBuilder.NewLog(updated, 9, pages));
        using (var hive = RegistryHive.Open(path))
        {
            Assert.Equal(2u, hive.OpenKey("Service")!.GetNumber("Start"));
        }
    }

    [Fact]
    public void DamagedOrOlderLog_IsNotApplied()
    {
        var (old, updated) = OldAndNew();
        var path = _folder.Write("SYSTEM", old);
        var log = HiveBuilder.NewLog(updated, 7, [.. Enumerable.Range(0, (updated.Length - 4096) / 4096)]);
        log[^1] ^= 1;
        _folder.Write("SYSTEM.LOG1", log);
        _folder.Write("SYSTEM.LOG2", HiveBuilder.NewLog(updated, 3, [0]));

        using var hive = RegistryHive.Open(path);

        Assert.Equal(RegistryHiveState.Dirty, hive.State);
        Assert.Equal(2u, hive.OpenKey("Service")!.GetNumber("Start"));
    }

    [Fact]
    public void CleanHive_IgnoresItsLogs()
    {
        var (_, updated) = OldAndNew();
        var builder = new HiveBuilder();
        builder.Key("Service").Set("Start", 2);
        var path = _folder.Write("SYSTEM", builder.Build());
        _folder.Write("SYSTEM.LOG1", HiveBuilder.NewLog(updated, 7, [0]));

        using var hive = RegistryHive.Open(path);

        Assert.Equal(RegistryHiveState.Clean, hive.State);
        Assert.Equal(2u, hive.OpenKey("Service")!.GetNumber("Start"));
    }

    [Fact]
    public void Marvin32_MatchesAnEntryWrittenByWindows()
    {
        // En-tête d'une entrée de journal écrite par Windows 10 : les 8 derniers octets sont l'empreinte des 32 premiers.
        var entry = Convert.FromHexString("48764C45001E0000000000000300000000500000010000005D1E700717A84647677287F6AFDC37E6");

        Assert.Equal(BinaryPrimitives.ReadUInt64LittleEndian(entry.AsSpan(32)), HiveLog.Marvin32(entry.AsSpan(0, 32)));
    }

    /// <summary>Même parcours sur les ruches d'une vraie image, quand elles sont fournies (jamais dans le dépôt).</summary>
    [Fact]
    public void RealHives_AreReadWithoutDamage()
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_REAL_HIVES") is not { Length: > 0 } folder)
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(folder))
        {
            using var hive = RegistryHive.Open(path);
            var keys = 0;
            foreach (var key in Walk(hive.Root))
            {
                keys++;
                Assert.Equal(key.ValueCount, key.GetValues().Count);
            }

            Assert.True(keys > 100, path);
            Assert.Equal(0, hive.DamagedCells);
        }
    }

    /// <summary>Services des mêmes ruches, comparés à la liste établie par Windows (<c>nom|type|démarrage|…</c>) si elle est à côté.</summary>
    [Fact]
    public async Task RealHives_GiveTheServicesSeenByWindows()
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_REAL_HIVES") is not { Length: > 0 } folder)
        {
            return;
        }

        _folder.Write(@"Windows\System32\config\SYSTEM", File.ReadAllBytes(Path.Combine(folder, "ruche-SYSTEM")));
        _folder.Write(@"Windows\System32\config\DRIVERS", File.ReadAllBytes(Path.Combine(folder, "ruche-DRIVERS")));
        IImageInventory inventory = new OfflineImageInventory(new PhysicalFileSystem());
        var services = (await inventory.GetServicesAsync(_folder.Path)).ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        var expected = File.ReadAllLines(Path.Combine(folder, "..", "services.txt"))
            .Select(line => line.Split('|')).Where(f => f.Length > 6 && int.TryParse(f[1], out _)).ToList();

        Assert.Equal(expected.Select(f => f[0]).Order(StringComparer.OrdinalIgnoreCase), services.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Assert.All(expected, f => Assert.Equal((f[1], f[2]), ($"{services[f[0]].Type}", $"{(int?)(services[f[0]].StartMode is ServiceStartMode.AutomaticDelayed ? ServiceStartMode.Automatic : services[f[0]].StartMode)}")));
        Assert.NotEmpty(await inventory.GetDriversAsync(_folder.Path));
    }

    private static (byte[] Old, byte[] Updated) OldAndNew()
    {
        var before = new HiveBuilder { PrimarySequence = 8 };
        before.Key("Service").Set("Start", 2).Set("Texte", new string('a', 6000));
        var after = new HiveBuilder { PrimarySequence = 8 };
        after.Key("Service").Set("Start", 4).Set("Texte", new string('b', 6000));
        after.Key("Ajoutée");
        return (before.Build(), after.Build());
    }

    private static IEnumerable<RegistryHiveKey> Walk(RegistryHiveKey key)
    {
        foreach (var child in key.EnumerateSubKeys())
        {
            yield return child;
            foreach (var descendant in Walk(child))
            {
                yield return descendant;
            }
        }
    }

    private RegistryHive Open(HiveBuilder builder) => RegistryHive.Open(_folder.Write("ruche", builder.Build()));
}
