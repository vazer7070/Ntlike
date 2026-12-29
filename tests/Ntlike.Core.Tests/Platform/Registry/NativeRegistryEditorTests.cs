using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Platform.Windows.Registry;
using static Ntlike.Core.Tests.Registry.RegistryTestSupport;

namespace Ntlike.Core.Tests.Platform.Registry;

/// <summary>
/// Écriture native du registre : préparation des opérations (indépendante du système) et comportement hors Windows.
/// Aucun test n'écrit dans le registre : sous Windows, seuls des refus de validation (aucune écriture) et la lecture
/// d'une clé absente sont exercés.
/// </summary>
public class NativeRegistryEditorTests
{
    private const string Key = @"HKLM\NTLIKE_SOFTWARE\Ntlike";

    [Fact]
    public void Availability_follows_the_operating_system()
    {
        Assert.Equal(OperatingSystem.IsWindows(), new NativeRegistryEditor().IsAvailable);
    }

    [Fact]
    public void Writes_are_refused_outside_windows_and_validated_before_writing_on_windows()
    {
        var editor = new NativeRegistryEditor();
        RegistryOperation[] hostRegistry = [RegistryOperation.SetDword(@"HKLM\SOFTWARE\Ntlike", "Test", 1)];

        Assert.Throws<ArgumentNullException>(() => editor.Apply(null!, verify: true));
        if (OperatingSystem.IsWindows())
        {
            Assert.Empty(editor.Apply([], verify: true));
            var error = Assert.Throws<ArgumentException>(() => editor.Apply(hostRegistry, verify: true));
            Assert.Contains("aucune écriture effectuée", error.Message);
            Assert.Contains(@"HKLM\NTLIKE_*", error.Message);
            Assert.Throws<ArgumentException>(() => editor.Apply([null!], verify: true));
        }
        else
        {
            var error = Assert.Throws<PlatformNotSupportedException>(() => editor.Apply(hostRegistry, verify: true));
            Assert.Contains("n'est disponible que sous Windows", error.Message);
            Assert.Throws<PlatformNotSupportedException>(() => editor.Apply([], verify: false));
        }
    }

    [Fact]
    public void Reads_are_refused_outside_windows()
    {
        var editor = new NativeRegistryEditor();
        const string absent = @"HKLM\NTLIKE_TESTS_ABSENT\Ntlike";

        if (OperatingSystem.IsWindows())
        {
            Assert.False(editor.KeyExists(absent));
            Assert.Null(editor.ReadDword(absent, "Valeur"));
            Assert.Null(editor.ReadString(absent, "Valeur"));
            Assert.Empty(editor.GetSubKeyNames(absent));
            Assert.Empty(editor.GetValueNames(absent));
            Assert.Contains(@"\REGISTRY\MACHINE\SOFTWARE", editor.GetValueNames(OfflineHives.LoadedHivesKey));
        }
        else
        {
            Assert.Throws<PlatformNotSupportedException>(() => editor.GetSubKeyNames(absent));
            Assert.Throws<PlatformNotSupportedException>(() => editor.GetValueNames(absent));
            Assert.Throws<PlatformNotSupportedException>(() => editor.KeyExists(absent));
            Assert.Throws<PlatformNotSupportedException>(() => editor.ReadDword(absent, "Valeur"));
            Assert.Throws<PlatformNotSupportedException>(() => editor.ReadString(absent, "Valeur"));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("HKLM")]
    [InlineData(@"HKCU\Software\Ntlike")]
    [InlineData(@"HKLM\\NTLIKE_SOFTWARE")]
    public void Read_keys_are_validated_first(string key)
    {
        var editor = new NativeRegistryEditor();

        Assert.Throws<ArgumentException>(() => editor.KeyExists(key));
        Assert.Throws<ArgumentException>(() => editor.ReadDword(key, "Valeur"));
        Assert.Throws<ArgumentException>(() => editor.ReadString(key, "Valeur"));
        Assert.Throws<ArgumentException>(() => editor.GetSubKeyNames(key));
        Assert.Throws<ArgumentException>(() => editor.GetValueNames(key));
    }

    [Fact]
    public void Unhiding_packages_only_targets_a_mounted_hive()
    {
        var editor = new NativeRegistryEditor();

        // Validation avant toute activation de privilège, sur tous les systèmes.
        Assert.Throws<ArgumentException>(() => editor.UnhidePackages(@"HKLM\SOFTWARE"));
        Assert.Throws<ArgumentException>(() => editor.UnhidePackages(@"HKLM\NTLIKE_SOFTWARE\Microsoft"));
        if (OperatingSystem.IsWindows())
        {
            // Ruche absente (ou privilèges indisponibles sans élévation) : aucune écriture.
            Assert.Throws<InvalidOperationException>(() => editor.UnhidePackages(@"HKLM\NTLIKE_TESTS_ABSENT"));
        }
        else
        {
            Assert.Throws<PlatformNotSupportedException>(() => editor.UnhidePackages(@"HKLM\NTLIKE_SOFTWARE"));
        }
    }

    [Theory]
    [InlineData(@"HKLM\NTLIKE_SOFTWARE\Policies", @"NTLIKE_SOFTWARE\Policies")]
    [InlineData(@"HKEY_LOCAL_MACHINE\NTLIKE_SYSTEM\ControlSet001\Services\", @"NTLIKE_SYSTEM\ControlSet001\Services")]
    [InlineData(@"hklm\ntlike_pe_system\Setup\LabConfig", @"ntlike_pe_system\Setup\LabConfig")]
    [InlineData(@"  HKLM\NTLIKE_DEFAULTUSER  ", "NTLIKE_DEFAULTUSER")]
    [InlineData(@"HKLM\NTLIKE_SOFTWARE\Classes\MIME\Database\Content Type\text/xml", @"NTLIKE_SOFTWARE\Classes\MIME\Database\Content Type\text/xml")]
    public void Mounted_keys_become_machine_subkeys(string key, string expected)
    {
        Assert.Equal(expected, NativeRegistryOperation.ToMachineSubKey(key, requireOfflineMount: true));
        Assert.True(NativeRegistryOperation.TryGetMachineSubKey(key, requireOfflineMount: true, out var subKey, out var error));
        Assert.Equal(expected, subKey);
        Assert.Null(error);
    }

    [Fact]
    public void Host_keys_are_readable_but_never_writable()
    {
        Assert.Equal(@"SOFTWARE\Microsoft", NativeRegistryOperation.ToMachineSubKey(@"HKLM\SOFTWARE\Microsoft", requireOfflineMount: false));

        var error = Assert.Throws<ArgumentException>(() => NativeRegistryOperation.ToMachineSubKey(@"HKLM\SOFTWARE\Microsoft", requireOfflineMount: true));
        Assert.Equal("key", error.ParamName);
        Assert.StartsWith(
            @"écriture refusée dans « HKLM\SOFTWARE\Microsoft » : seules les ruches hors ligne chargées sous HKLM\NTLIKE_* peuvent être modifiées.",
            error.Message);
    }

    [Theory]
    [InlineData(null, "clé de registre vide")]
    [InlineData("  ", "clé de registre vide")]
    [InlineData(@"HKCU\Software\Ntlike", "seules les clés de HKEY_LOCAL_MACHINE")]
    [InlineData(@"HKU\.DEFAULT\Software", "seules les clés de HKEY_LOCAL_MACHINE")]
    [InlineData("HKLM", "seules les clés de HKEY_LOCAL_MACHINE")]
    [InlineData(@"HKLM\", "seules les clés de HKEY_LOCAL_MACHINE")]
    [InlineData(@"HKLMX\NTLIKE_SOFTWARE", "seules les clés de HKEY_LOCAL_MACHINE")]
    [InlineData(@"HKLM\\NTLIKE_SOFTWARE", "mal formée")]
    [InlineData(@"HKLM\NTLIKE_SOFTWARE\\Policies", "mal formée")]
    [InlineData("HKLM\\NTLIKE_SOFTWARE\\a\tb", "mal formée")]
    public void Malformed_keys_are_explained(string? key, string reason)
    {
        Assert.False(NativeRegistryOperation.TryGetMachineSubKey(key, requireOfflineMount: false, out var subKey, out var error));
        Assert.Null(subKey);
        Assert.Contains(reason, error);
    }

    [Fact]
    public void Values_are_encoded_for_the_native_api()
    {
        var dword = NativeRegistryOperation.Prepare(RegistryOperation.SetDword(Key, "Taille", 0x12345678));
        Assert.Equal(RegistryOperationKind.SetValue, dword.Kind);
        Assert.Equal(Key, dword.Key);
        Assert.Equal(@"NTLIKE_SOFTWARE\Ntlike", dword.SubKey);
        Assert.Equal("Taille", dword.ValueName);
        Assert.Equal("« Taille »", dword.ValueLabel);
        Assert.Equal(RegistryValueEncoder.RegDword, dword.NativeType);
        Assert.Equal(new byte[] { 0x78, 0x56, 0x34, 0x12 }, dword.Data);

        var text = NativeRegistryOperation.Prepare(RegistryOperation.SetString(Key, null, @"%SystemRoot%\été", RegistryValueType.ExpandString));
        Assert.Equal("(par défaut)", text.ValueLabel);
        Assert.Equal(RegistryValueEncoder.RegExpandSz, text.NativeType);
        Assert.Equal(Encoding.Unicode.GetBytes("%SystemRoot%\\été\0"), text.Data);

        var qword = NativeRegistryOperation.Prepare(Value(RegistryValueType.QWord, "0x0102030405060708"));
        Assert.Equal(RegistryValueEncoder.RegQword, qword.NativeType);
        Assert.Equal(new byte[] { 8, 7, 6, 5, 4, 3, 2, 1 }, qword.Data);

        var binary = NativeRegistryOperation.Prepare(Value(RegistryValueType.Binary, "01,ff"));
        Assert.Equal(RegistryValueEncoder.RegBinary, binary.NativeType);
        Assert.Equal(new byte[] { 0x01, 0xFF }, binary.Data);

        var list = NativeRegistryOperation.Prepare(Value(RegistryValueType.MultiString, "a\nb"));
        Assert.Equal(RegistryValueEncoder.RegMultiSz, list.NativeType);
        Assert.Equal(Encoding.Unicode.GetBytes("a\0b\0\0"), list.Data);
    }

    [Fact]
    public void Key_and_deletion_operations_carry_no_data()
    {
        RegistryOperation[] operations =
        [
            new RegistryOperation { Kind = RegistryOperationKind.CreateKey, Key = Key + @"\Nouvelle" },
            RegistryOperation.DeleteValue(Key, "Ancienne"),
            RegistryOperation.DeleteKey(Key + @"\Ancienne"),
            RegistryOperation.DeleteKey(@"HKLM\NTLIKE_PE_SYSTEM\Setup\LabConfig"),
            RegistryOperation.DeleteKey(@"HKLM\NTLIKE_SYSTEM\ControlSet001\Services\DiagTrack"),
        ];

        foreach (var operation in operations)
        {
            var prepared = NativeRegistryOperation.Prepare(operation);
            Assert.Same(operation, prepared.Source);
            Assert.Equal(RegistryValueEncoder.RegNone, prepared.NativeType);
            Assert.Empty(prepared.Data);
        }
    }

    [Fact]
    public void Refused_operations_are_explained()
    {
        AssertRefused(null, "opération nulle.");
        AssertRefused(Value(RegistryValueType.DWord, "abc"), "opération invalide (", "donnée « abc » invalide pour le type REG_DWORD");
        AssertRefused(new RegistryOperation { Kind = (RegistryOperationKind)42, Key = Key }, "nature d'opération inconnue (42)");
        AssertRefused(new RegistryOperation { Kind = RegistryOperationKind.DeleteKey, Key = " " }, "clé de registre vide.");
        AssertRefused(
            RegistryOperation.SetDword(@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack", "Start", 4),
            @"jeton {ControlSet} non résolu dans la clé « HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack ».");
        AssertRefused(
            RegistryOperation.SetDword(@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack", "Start", 4),
            @"écriture refusée dans « HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack »");
        AssertRefused(RegistryOperation.SetDword(@"HKCU\Software\Ntlike", "A", 1), "seules les clés de HKEY_LOCAL_MACHINE");
        AssertRefused(RegistryOperation.SetDword(Key, "a\0b", 1), @"nom de valeur invalide (caractère nul) dans « HKLM\NTLIKE_SOFTWARE\Ntlike ».");
    }

    [Theory]
    [InlineData(@"HKLM\NTLIKE_SOFTWARE")]
    [InlineData(@"HKLM\NTLIKE_PE_SYSTEM\")]
    [InlineData(@"HKEY_LOCAL_MACHINE\NTLIKE_DEFAULTUSER")]
    public void Deleting_a_hive_root_is_refused(string key)
    {
        AssertRefused(RegistryOperation.DeleteKey(key), $"suppression de la clé « {key} » refusée : racine de ruche");
    }

    [Theory]
    [InlineData(@"HKLM\NTLIKE_SOFTWARE\Policies")]
    [InlineData(@"HKLM\NTLIKE_SYSTEM\ControlSet002")]
    public void Deleting_an_essential_key_is_accepted(string key)
    {
        Assert.Single(NativeRegistryOperation.PrepareAll([RegistryOperation.DeleteKey(key)]));
    }

    [Fact]
    public void Batches_are_prepared_in_order()
    {
        RegistryOperation[] operations = [RegistryOperation.SetDword(Key, "A", 1), RegistryOperation.DeleteValue(Key, "B"), RegistryOperation.DeleteKey(Key + @"\C")];

        Assert.Equal(operations, NativeRegistryOperation.PrepareAll(operations).Select(p => p.Source));
        Assert.Empty(NativeRegistryOperation.PrepareAll([]));
    }

    [Fact]
    public void A_batch_with_refused_operations_is_rejected_as_a_whole()
    {
        RegistryOperation[] operations =
        [
            RegistryOperation.SetDword(@"HKLM\SOFTWARE\Ntlike", "A", 1),
            RegistryOperation.SetDword(Key, "B", 1),
            RegistryOperation.DeleteKey(@"HKLM\NTLIKE_SOFTWARE"),
        ];

        var error = Assert.Throws<ArgumentException>(() => NativeRegistryOperation.PrepareAll(operations));

        Assert.Equal("operations", error.ParamName);
        var lines = error.Message.Split(Environment.NewLine);
        Assert.Equal(3, lines.Length);
        Assert.Equal("Opérations de registre refusées, aucune écriture effectuée :", lines[0]);
        Assert.StartsWith(@"n° 1 : écriture refusée dans « HKLM\SOFTWARE\Ntlike »", lines[1]);
        Assert.StartsWith(@"n° 3 : suppression de la clé « HKLM\NTLIKE_SOFTWARE » refusée", lines[2]);
        Assert.Throws<ArgumentNullException>(() => NativeRegistryOperation.PrepareAll(null!));
    }

    [Theory]
    [InlineData(null, "ControlSet001")]
    [InlineData(0u, "ControlSet001")]
    [InlineData(2u, "ControlSet002")]
    public void Control_set_tokens_are_resolved_before_preparation(uint? current, string controlSet)
    {
        RegistryOperation[] operations = [RegistryOperation.SetDword(@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack", "Start", 4)];
        Assert.Throws<ArgumentException>(() => NativeRegistryOperation.PrepareAll(operations));

        var prepared = Assert.Single(NativeRegistryOperation.PrepareAll(ControlSetResolver.Resolve(operations, _ => current)));

        Assert.Equal($@"NTLIKE_SYSTEM\{controlSet}\Services\DiagTrack", prepared.SubKey);
    }

    [Fact]
    public void Verification_reports_differences()
    {
        var operation = NativeRegistryOperation.Prepare(RegistryOperation.SetDword(Key, "A", 1));

        Assert.Null(operation.DescribeMismatch(RegistryValueEncoder.RegDword, new byte[] { 1, 0, 0, 0 }));
        Assert.Equal(
            @"Vérification : valeur « A » de « HKLM\NTLIKE_SOFTWARE\Ntlike » absente après écriture.",
            operation.DescribeMismatch(null, []));
        Assert.Equal(
            @"Vérification : valeur « A » de « HKLM\NTLIKE_SOFTWARE\Ntlike » de type REG_SZ au lieu de REG_DWORD.",
            operation.DescribeMismatch(RegistryValueEncoder.RegSz, new byte[] { 1, 0, 0, 0 }));
        Assert.Equal(
            @"Vérification : valeur « A » de « HKLM\NTLIKE_SOFTWARE\Ntlike » relue (2 octets) différente de la valeur écrite (4 octets).",
            operation.DescribeMismatch(RegistryValueEncoder.RegDword, new byte[] { 1, 0 }));
        Assert.NotNull(operation.DescribeMismatch(RegistryValueEncoder.RegDword, new byte[] { 2, 0, 0, 0 }));
    }

    [Theory]
    [InlineData(0, "REG_NONE")]
    [InlineData(1, "REG_SZ")]
    [InlineData(2, "REG_EXPAND_SZ")]
    [InlineData(3, "REG_BINARY")]
    [InlineData(4, "REG_DWORD")]
    [InlineData(7, "REG_MULTI_SZ")]
    [InlineData(11, "REG_QWORD")]
    [InlineData(6, "6")]
    public void Native_types_are_named(int type, string expected)
    {
        Assert.Equal(expected, NativeRegistryOperation.TypeName(type));
    }

    [Fact]
    public void Raw_values_are_decoded_by_type()
    {
        Assert.Equal(1u, NativeRegistryEditor.DecodeDword(RegistryValueEncoder.RegDword, [1, 0, 0, 0]));
        Assert.Equal(0x12345678u, NativeRegistryEditor.DecodeDword(RegistryValueEncoder.RegDword, [0x78, 0x56, 0x34, 0x12, 0xFF]));
        Assert.Null(NativeRegistryEditor.DecodeDword(RegistryValueEncoder.RegDword, [1, 0]));
        Assert.Null(NativeRegistryEditor.DecodeDword(RegistryValueEncoder.RegQword, [1, 0, 0, 0, 0, 0, 0, 0]));
        Assert.Null(NativeRegistryEditor.DecodeDword(RegistryValueEncoder.RegBinary, [1, 0, 0, 0]));

        Assert.Equal(["fr-FR", "en-US"], NativeRegistryEditor.DecodeStrings(RegistryValueEncoder.RegMultiSz, Encoding.Unicode.GetBytes("fr-FR\0en-US\0\0")));
        Assert.Equal(["Contoso"], NativeRegistryEditor.DecodeStrings(RegistryValueEncoder.RegSz, Encoding.Unicode.GetBytes("Contoso\0")));
        Assert.Empty(NativeRegistryEditor.DecodeStrings(RegistryValueEncoder.RegDword, [1, 0, 0, 0]));
        Assert.Equal("Contoso", NativeRegistryEditor.DecodeString(RegistryValueEncoder.RegSz, Encoding.Unicode.GetBytes("Contoso\0")));
        Assert.Equal(@"%SystemRoot%\oem.bmp", NativeRegistryEditor.DecodeString(RegistryValueEncoder.RegExpandSz, Encoding.Unicode.GetBytes("%SystemRoot%\\oem.bmp\0")));
        Assert.Equal("été", NativeRegistryEditor.DecodeString(RegistryValueEncoder.RegSz, Encoding.Unicode.GetBytes("été")));
        Assert.Equal(string.Empty, NativeRegistryEditor.DecodeString(RegistryValueEncoder.RegSz, []));
        Assert.Null(NativeRegistryEditor.DecodeString(RegistryValueEncoder.RegMultiSz, Encoding.Unicode.GetBytes("a\0\0")));
        Assert.Null(NativeRegistryEditor.DecodeString(RegistryValueEncoder.RegDword, [1, 0, 0, 0]));
    }

    [Fact]
    public void Encoded_values_are_read_back_unchanged()
    {
        var dword = NativeRegistryOperation.Prepare(RegistryOperation.SetDword(Key, "A", uint.MaxValue));
        Assert.Equal(uint.MaxValue, NativeRegistryEditor.DecodeDword(dword.NativeType, dword.Data));

        var text = NativeRegistryOperation.Prepare(RegistryOperation.SetString(Key, "B", @"C:\Windows\System32\oemlogo.bmp"));
        Assert.Equal(@"C:\Windows\System32\oemlogo.bmp", NativeRegistryEditor.DecodeString(text.NativeType, text.Data));
    }

    [Fact]
    public void Every_operation_planned_from_the_catalogs_is_accepted_by_the_native_editor()
    {
        var preset = WithTweaks([.. TweakCatalog.Default.Entries.Select(e => e.Id)]);
        preset.Services.Changes.AddRange(ServiceCatalog.Default.Entries.Select(e => new ServiceChange { Name = e.ServiceName, StartMode = ServiceStartMode.Manual }));
        preset.Settings = new SystemSettingsOptions
        {
            Oem = new OemInformation
            {
                Manufacturer = "Contoso",
                Model = "Poste de travail",
                SupportUrl = "https://support.contoso.example",
                SupportPhone = "01 02 03 04 05",
                SupportHours = "9 h – 18 h",
            },
        };
        var install = Install(preset, info: Edition("Professional"));
        var boot = TestContexts.Create(
            new Preset { Name = "Test", BootImage = new BootImageOptions { Enabled = true, BypassHardwareRequirements = true } },
            kind: ImageTargetKind.BootSetup);

        var operations = RegistryPlanner.ApplyRegistry(install)
            .Concat(RegistryPlanner.ApplyBootImageRegistry(boot))
            .SelectMany(s => s.Actions.OfType<ApplyRegistryAction>())
            .SelectMany(a => a.Operations)
            .ToList();

        Assert.True(operations.Count > 100, $"{operations.Count} opération(s) seulement.");
        Assert.Equal(operations.Count, NativeRegistryOperation.PrepareAll(ControlSetResolver.Resolve(operations, _ => 1)).Count);
    }

    private static RegistryOperation Value(RegistryValueType type, string data) =>
        new() { Kind = RegistryOperationKind.SetValue, Key = Key, Name = "Valeur", Type = type, Data = data };

    private static void AssertRefused(RegistryOperation? operation, params string[] fragments)
    {
        Assert.False(NativeRegistryOperation.TryPrepare(operation, out var prepared, out var error));
        Assert.Null(prepared);
        Assert.NotNull(error);
        foreach (var fragment in fragments)
        {
            Assert.Contains(fragment, error);
        }

        if (operation is not null)
        {
            var exception = Assert.Throws<ArgumentException>(() => NativeRegistryOperation.Prepare(operation));
            Assert.Equal("operation", exception.ParamName);
            Assert.StartsWith(error, exception.Message);
        }
    }
}
