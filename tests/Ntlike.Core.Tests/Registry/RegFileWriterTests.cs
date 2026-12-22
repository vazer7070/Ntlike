using System.Text;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Tests.Registry;

public class RegFileWriterTests
{
    private const string Key = @"HKLM\NTLIKE_SOFTWARE\Policies\Microsoft\Windows\DataCollection";

    [Fact]
    public void WritesHeaderKeysAndDword()
    {
        var text = RegFileWriter.Write([RegistryOperation.SetDword(Key, "AllowTelemetry", 0)]);

        Assert.StartsWith("Windows Registry Editor Version 5.00\r\n\r\n[HKEY_LOCAL_MACHINE\\NTLIKE_SOFTWARE\\Policies\\Microsoft\\Windows\\DataCollection]\r\n", text);
        Assert.Contains("\"AllowTelemetry\"=dword:00000000\r\n", text);
        Assert.DoesNotContain("\n", text.Replace("\r\n", string.Empty));
    }

    [Fact]
    public void GroupsConsecutiveOperationsOnSameKey()
    {
        var text = RegFileWriter.Write(
        [
            RegistryOperation.SetDword(Key, "A", 1),
            RegistryOperation.SetDword(Key.ToUpperInvariant(), "B", 2),
            RegistryOperation.SetDword(@"HKLM\NTLIKE_SOFTWARE\Other", "C", 3),
        ]);

        Assert.Equal(2, text.Split("[HKEY_LOCAL_MACHINE").Length - 1);
    }

    [Fact]
    public void EscapesStringsAndDefaultValue()
    {
        var text = RegFileWriter.Write(
        [
            RegistryOperation.SetString(@"HKCU\Software\Test", null, "défaut"),
            RegistryOperation.SetString(@"HKCU\Software\Test", "Path", @"C:\Program Files\""x"""),
        ]);

        Assert.Contains("[HKEY_CURRENT_USER\\Software\\Test]", text);
        Assert.Contains("@=\"défaut\"", text);
        Assert.Contains("\"Path\"=\"C:\\\\Program Files\\\\\\\"x\\\"\"", text);
    }

    [Fact]
    public void WritesDeleteValueAndDeleteKey()
    {
        var text = RegFileWriter.Write(
        [
            RegistryOperation.DeleteValue(@"HKLM\NTLIKE_SOFTWARE\Run", "OneDrive"),
            RegistryOperation.DeleteKey(@"HKLM\NTLIKE_SOFTWARE\Gone"),
        ]);

        Assert.Contains("\"OneDrive\"=-", text);
        Assert.Contains("[-HKEY_LOCAL_MACHINE\\NTLIKE_SOFTWARE\\Gone]", text);
    }

    [Fact]
    public void EncodesExpandMultiQwordAndBinary()
    {
        var text = RegFileWriter.Write(
        [
            RegistryOperation.SetString(@"HKLM\X", "E", "%A%", RegistryValueType.ExpandString),
            RegistryOperation.SetString(@"HKLM\X", "M", "a\nb", RegistryValueType.MultiString),
            new RegistryOperation { Key = @"HKLM\X", Name = "Q", Type = RegistryValueType.QWord, Data = "0x0102" },
            new RegistryOperation { Key = @"HKLM\X", Name = "B", Type = RegistryValueType.Binary, Data = "01,ff" },
        ]);

        Assert.Contains("\"E\"=hex(2):25,00,41,00,25,00,00,00", text);
        Assert.Contains("\"M\"=hex(7):61,00,00,00,62,00,00,00,00,00", text);
        Assert.Contains("\"Q\"=hex(b):02,01,00,00,00,00,00,00", text);
        Assert.Contains("\"B\"=hex:01,ff", text);
    }

    [Fact]
    public void WrapsLongHexLinesLikeRegedit()
    {
        var text = RegFileWriter.Write([RegistryOperation.SetString(@"HKLM\X", "Long", new string('x', 60), RegistryValueType.ExpandString)]);
        var lines = text.Split("\r\n");

        Assert.All(lines, l => Assert.True(l.Length <= 80, $"Ligne trop longue ({l.Length}) : {l}"));
        Assert.Contains(lines, l => l.EndsWith(",\\", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("0", 0u)]
    [InlineData("4294967295", uint.MaxValue)]
    [InlineData("-1", uint.MaxValue)]
    [InlineData("0x10", 16u)]
    public void ParsesDword(string data, uint expected) => Assert.Equal(expected, RegFileWriter.ParseDword(data));

    [Fact]
    public void RejectsInvalidBinary() => Assert.Throws<FormatException>(() => RegFileWriter.ParseBinary("zz"));

    [Fact]
    public void RejectsUnknownRoot() => Assert.Throws<FormatException>(() => RegFileWriter.FullKey(@"HKXX\Software"));

    [Theory]
    [InlineData(@"HKLM\NTLIKE_SOFTWARE\Classes\MIME\Database\Content Type\text/xml", @"HKEY_LOCAL_MACHINE\NTLIKE_SOFTWARE\Classes\MIME\Database\Content Type\text/xml")]
    [InlineData(@" hkey_local_machine\X\a/b\ ", @"HKEY_LOCAL_MACHINE\X\a/b")]
    [InlineData("HKCU", "HKEY_CURRENT_USER")]
    public void FullKeyKeepsForwardSlashesOfKeyNames(string key, string expected) =>
        Assert.Equal(expected, RegFileWriter.FullKey(key));

    [Fact]
    public void ForwardSlashIsNotARootSeparator() =>
        Assert.Throws<FormatException>(() => RegFileWriter.FullKey("HKLM/SOFTWARE"));

    [Fact]
    public void KeyNamesWithForwardSlashSurviveTheOfflineRoundTrip()
    {
        const string source = "Windows Registry Editor Version 5.00\r\n\r\n"
            + "[HKEY_CLASSES_ROOT\\MIME\\Database\\Content Type\\text/xml]\r\n\"Extension\"=\".xml\"\r\n\r\n"
            + "[-HKEY_LOCAL_MACHINE\\SOFTWARE\\Classes\\MIME\\Database\\Content Type\\application/x-ntlike]\r\n";
        const string root = @"HKLM\NTLIKE_SOFTWARE\Classes\MIME\Database\Content Type\";

        var operations = OfflineRegistryTranslator.Translate(RegFileParser.Parse(source).Operations, forwardSlashIsSeparator: false).OfflineOperations;
        var written = RegFileWriter.Write(operations);
        var again = RegFileParser.Parse(written);

        Assert.Equal([root + "text/xml", root + "application/x-ntlike"], operations.Select(o => o.Key));
        Assert.Contains("[HKEY_LOCAL_MACHINE\\NTLIKE_SOFTWARE\\Classes\\MIME\\Database\\Content Type\\text/xml]\r\n\"Extension\"=\".xml\"", written);
        Assert.Contains("[-HKEY_LOCAL_MACHINE\\NTLIKE_SOFTWARE\\Classes\\MIME\\Database\\Content Type\\application/x-ntlike]", written);
        Assert.Empty(again.Diagnostics);
        Assert.Equal(
            operations.Select(o => (o.Kind, RegFileWriter.FullKey(o.Key), o.Name, o.Data)),
            again.Operations.Select(o => (o.Kind, RegFileWriter.FullKey(o.Key), o.Name, o.Data)));

        var registry = new InMemoryRegistryEditor();
        registry.Set(root + "application/x-ntlike", null, RegistryValueType.String, "à supprimer");
        registry.Set(root + @"application\x-ntlike", null, RegistryValueType.String, "autre clé");
        registry.Apply(operations, verify: true);
        Assert.Equal(".xml", registry.ReadString(root + "text/xml", "Extension"));
        Assert.False(registry.KeyExists(root + @"text\xml"));
        Assert.False(registry.KeyExists(root + "application/x-ntlike"));
        Assert.True(registry.KeyExists(root + @"application\x-ntlike"));
    }

    [Fact]
    public void ControlSetTokenIsResolvedFromSelectCurrent()
    {
        var registry = new InMemoryRegistryEditor();
        registry.Set(@"HKLM\NTLIKE_SYSTEM\Select", "Current", RegistryValueType.DWord, "2");
        var operations = ControlSetResolver.Resolve(
            [RegistryOperation.SetDword(@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack", "Start", 4)],
            key => registry.ReadDword(key, "Current"));

        Assert.Equal(@"HKLM\NTLIKE_SYSTEM\ControlSet002\Services\DiagTrack", operations[0].Key);
        registry.Apply(operations, verify: true);
        Assert.Equal(4u, registry.ReadDword(@"HKLM\NTLIKE_SYSTEM\ControlSet002\Services\DiagTrack", "Start"));
    }

    [Fact]
    public void ControlSetDefaultsToOneWhenSelectMissing()
    {
        var operations = ControlSetResolver.Resolve(
            [RegistryOperation.SetDword(@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Control\X", "Y", 1)],
            _ => null);

        Assert.Equal(@"HKLM\NTLIKE_SYSTEM\ControlSet001\Control\X", operations[0].Key);
    }

    [Fact]
    public void InMemoryEditorRejectsUnresolvedToken() =>
        Assert.Throws<InvalidOperationException>(() => new InMemoryRegistryEditor().Apply(
            [RegistryOperation.SetDword(@"HKLM\NTLIKE_SYSTEM\{ControlSet}\X", "Y", 1)], verify: false));

    [Fact]
    public void Utf16EncodingRoundTripsNonAscii()
    {
        var text = RegFileWriter.Write([RegistryOperation.SetString(@"HKLM\X", "Nom", "Éditeur ü")]);
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray();

        Assert.Equal(0xFF, bytes[0]);
        Assert.Equal(0xFE, bytes[1]);
        Assert.Contains("Éditeur ü", Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2));
    }
}
