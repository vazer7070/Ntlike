using System.Diagnostics;
using System.Globalization;
using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Registry;

public class RegFileParserTests
{
    private const string Header = RegFileParser.Regedit5Header;
    private const string Key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Ntlike\Test";

    [Fact]
    public void Parses_every_value_kind()
    {
        var result = Parse(
            Header,
            string.Empty,
            "; commentaire",
            $"[{Key}]",
            "\"Chaine\"=\"valeur\"",
            "@=\"défaut\"",
            "\"Echappe\"=\"C:\\\\Program Files\\\\\\\"x\\\"\"",
            "\"Dword\"=dword:0000002a",
            "\"Binaire\"=hex:01,ff,00",
            "\"Aucun\"=hex(0):",
            "\"Sz\"=hex(1):41,00,42,00,00,00",
            "\"Expand\"=hex(2):25,00,53,00,79,00,73,00,74,00,65,00,6d,00,52,00,6f,00,6f,00,74,00,25,00,00,00",
            "\"Multi\"=hex(7):61,00,00,00,62,00,00,00,00,00",
            "\"Dword4\"=hex(4):2a,00,00,00",
            "\"Qword\"=hex(b):01,02,00,00,00,00,00,00",
            "\"Supprimee\"=-",
            "@=-");

        Assert.Equal(RegFileFormat.Regedit5, result.Format);
        Assert.Empty(result.Diagnostics);
        Assert.All(result.Operations, o => Assert.Equal(Key, o.Key));
        Assert.Equal(
        [
            (RegistryOperationKind.SetValue, "Chaine", RegistryValueType.String, "valeur"),
            (RegistryOperationKind.SetValue, null, RegistryValueType.String, "défaut"),
            (RegistryOperationKind.SetValue, "Echappe", RegistryValueType.String, "C:\\Program Files\\\"x\""),
            (RegistryOperationKind.SetValue, "Dword", RegistryValueType.DWord, "42"),
            (RegistryOperationKind.SetValue, "Binaire", RegistryValueType.Binary, "01,ff,00"),
            (RegistryOperationKind.SetValue, "Aucun", RegistryValueType.None, string.Empty),
            (RegistryOperationKind.SetValue, "Sz", RegistryValueType.String, "AB"),
            (RegistryOperationKind.SetValue, "Expand", RegistryValueType.ExpandString, "%SystemRoot%"),
            (RegistryOperationKind.SetValue, "Multi", RegistryValueType.MultiString, "a\nb"),
            (RegistryOperationKind.SetValue, "Dword4", RegistryValueType.DWord, "42"),
            (RegistryOperationKind.SetValue, "Qword", RegistryValueType.QWord, "513"),
            (RegistryOperationKind.DeleteValue, "Supprimee", RegistryValueType.DWord, null),
            (RegistryOperationKind.DeleteValue, null, RegistryValueType.DWord, null),
        ],
        result.Operations.Select(o => (o.Kind, o.Name, o.Type, o.Data)));
    }

    [Fact]
    public void Sections_produce_create_and_delete_key_operations()
    {
        var result = Parse(
            Header,
            @"[-HKEY_CURRENT_USER\Software\Old]",
            @"[HKEY_CURRENT_USER\Software\Empty]",
            string.Empty,
            @"[HKEY_CURRENT_USER\Software\Full\]",
            "\"a\"=dword:00000001",
            @"[HKEY_CURRENT_USER\Software\Last]");

        Assert.False(result.HasErrors);
        Assert.Equal(
        [
            (RegistryOperationKind.DeleteKey, @"HKEY_CURRENT_USER\Software\Old"),
            (RegistryOperationKind.CreateKey, @"HKEY_CURRENT_USER\Software\Empty"),
            (RegistryOperationKind.SetValue, @"HKEY_CURRENT_USER\Software\Full"),
            (RegistryOperationKind.CreateKey, @"HKEY_CURRENT_USER\Software\Last"),
        ],
        result.Operations.Select(o => (o.Kind, o.Key)));
    }

    [Fact]
    public void Section_with_only_deletions_does_not_create_the_key()
    {
        var result = Parse(Header, $"[{Key}]", "\"a\"=-");

        Assert.Equal(RegistryOperationKind.DeleteValue, Assert.Single(result.Operations).Kind);
    }

    [Fact]
    public void Continuation_lines_are_joined()
    {
        var result = Parse(
            Header,
            $"[{Key}]",
            "\"Long\"=hex:01,02,\\",
            "  03,04,\\",
            "  05",
            "\"Multi\"=hex(7):61,00,00,00,\\",
            "    62,00,00,00,00,00",
            "\"Chemin\"=\"C:\\\\\"",
            "\"Suivant\"=dword:00000001");

        Assert.Empty(result.Diagnostics);
        Assert.Equal(
        [
            ("Long", "01,02,03,04,05"),
            ("Multi", "a\nb"),
            ("Chemin", "C:\\"),
            ("Suivant", "1"),
        ],
        result.Operations.Select(o => (o.Name!, o.Data!)));
    }

    /// <summary>regedit écrit tels quels les sauts de ligne d'une chaîne, et les relit.</summary>
    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    public void Strings_may_span_several_lines(string newLine)
    {
        string[] file =
        [
            RegFileParser.Regedit5Header, "", @"[HKEY_LOCAL_MACHINE\SOFTWARE\X]",
            "\"Texte\"=\"un ", "", "  [deux]; \\\"cité\\\" C:\\\\", "trois\" ; commentaire", "@=\"", "\"", "\"Suite\"=dword:zz",
        ];

        var result = RegFileParser.Parse(string.Join(newLine, file));

        Assert.Equal(
            [("Texte", $"un {newLine}{newLine}  [deux]; \"cité\" C:\\{newLine}trois"), (null, newLine)],
            result.Operations.Select(o => (o.Name, o.Data)));
        Assert.Equal(10, Assert.Single(result.Diagnostics).Line);
        var written = RegFileParser.Parse(RegFileWriter.Write(result.Operations));
        Assert.Equal(result.Operations.Select(o => o.Data), written.Operations.Select(o => o.Data));
    }

    [Fact]
    public void Missing_quote_does_not_swallow_the_next_values()
    {
        var result = RegFileParser.Parse(string.Join("\r\n", RegFileParser.Regedit5Header, @"[HKEY_LOCAL_MACHINE\SOFTWARE\X]", "\"a\"=\"abc", "\"b\"=\"d\"", "\"c\"=dword:1"));

        Assert.Equal(["b", "c"], result.Operations.Select(o => o.Name));
        Assert.Equal("Ligne 3 : guillemet fermant manquant.", Assert.Single(result.Diagnostics).ToString());
    }

    [Fact]
    public void Comments_whitespace_and_case_are_tolerated()
    {
        var result = Parse(
            string.Empty,
            "  " + Header.ToLowerInvariant() + "  ",
            "; commentaire",
            $"  [{Key}] ; commentaire de section",
            "\"a\"=dword:00000001 ; commentaire",
            "\"b\" = \"x\" ; commentaire",
            "\"c\"=DWORD:FFFFFFFF",
            "\"d\"=HEX(2):41,00,00,00 ; commentaire",
            "\"e\"=hex: 01 , 02",
            "\"\"=\"nom vide\"");

        Assert.Empty(result.Diagnostics);
        Assert.Equal(
        [
            ("a", RegistryValueType.DWord, "1"),
            ("b", RegistryValueType.String, "x"),
            ("c", RegistryValueType.DWord, "4294967295"),
            ("d", RegistryValueType.ExpandString, "A"),
            ("e", RegistryValueType.Binary, "01,02"),
            (null, RegistryValueType.String, "nom vide"),
        ],
        result.Operations.Select(o => (o.Name, o.Type, o.Data!)));
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void Every_line_ending_is_accepted(string newLine)
    {
        var text = string.Join(newLine, Header, string.Empty, $"[{Key}]", "\"a\"=hex:01,\\", "  02", "\"b\"=dword:00000002");

        var result = RegFileParser.Parse(text);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(["01,02", "2"], result.Operations.Select(o => o.Data));
    }

    [Fact]
    public void Byte_order_mark_is_ignored()
    {
        var result = RegFileParser.Parse("\uFEFF" + Header + "\r\n[" + Key + "]\r\n\"a\"=dword:00000001\r\n");

        Assert.Equal(RegFileFormat.Regedit5, result.Format);
        Assert.Empty(result.Diagnostics);
        Assert.Single(result.Operations);
    }

    [Fact]
    public void Regedit4_strings_are_decoded_as_ansi()
    {
        var result = Parse(
            RegFileParser.Regedit4Header,
            string.Empty,
            $"[{Key}]",
            "\"Expand\"=hex(2):25,53,79,73,74,65,6d,52,6f,6f,74,25,00",
            "\"Accent\"=hex(1):e9,74,e9,00",
            "\"Multi\"=hex(7):61,00,62,00,00",
            "\"Texte\"=\"simple\"");

        Assert.Equal(RegFileFormat.Regedit4, result.Format);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(
        [
            (RegistryValueType.ExpandString, "%SystemRoot%"),
            (RegistryValueType.String, "été"),
            (RegistryValueType.MultiString, "a\nb"),
            (RegistryValueType.String, "simple"),
        ],
        result.Operations.Select(o => (o.Type, o.Data!)));
    }

    [Fact]
    public void Utf16_strings_keep_embedded_characters()
    {
        var text = string.Join(',', Encoding.Unicode.GetBytes("é\u65E5\0x\0").Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));

        var result = Parse(Header, $"[{Key}]", "\"Sz\"=hex(1):" + text, "\"Vide\"=hex(7):00,00", "\"Liste\"=hex(7):61,00,00,00,00,00,62,00,00,00,00,00");

        Assert.Empty(result.Diagnostics);
        Assert.Equal(["é\u65E5\0x", string.Empty, "a\n\nb"], result.Operations.Select(o => o.Data));
    }

    [Fact]
    public void Unicode_file_read_through_plan_inputs_is_parsed()
    {
        const string path = @"D:\Presets\réglages.reg";
        var content = string.Join("\r\n", Header, string.Empty, @"[HKEY_CURRENT_USER\Control Panel\Desktop]", "\"Wallpaper\"=\"C:\\\\Fonds d'écran\\\\été.jpg\"", string.Empty);
        var inputs = new InMemoryPlanInputs().AddText(path, content, Encoding.Unicode);

        Assert.Equal(new byte[] { 0xFF, 0xFE }, inputs.TryReadBytes(path)![..2]);
        var result = RegFileParser.Parse(inputs.TryReadText(path)!);

        Assert.Empty(result.Diagnostics);
        var operation = Assert.Single(result.Operations);
        Assert.Equal(@"C:\Fonds d'écran\été.jpg", operation.Data);
    }

    [Fact]
    public void Unknown_escape_is_kept_with_a_warning()
    {
        var result = Parse(Header, $"[{Key}]", "\"a\"=\"C:\\Windows\"");

        Assert.False(result.HasErrors);
        Assert.Equal(@"C:\Windows", Assert.Single(result.Operations).Data);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal(3, warning.Line);
        Assert.Contains("\\W", warning.Message);
    }

    [Theory]
    [InlineData("hex(5):00,00,00,01", "REG_DWORD_BIG_ENDIAN")]
    [InlineData("hex(6):41,00", "REG_LINK")]
    [InlineData("hex(8):00", "REG_RESOURCE_LIST")]
    [InlineData("hex(9):00", "REG_FULL_RESOURCE_DESCRIPTOR")]
    [InlineData("hex(a):00", "REG_RESOURCE_REQUIREMENTS_LIST")]
    [InlineData("hex(1f):00", "hex(1f)")]
    public void Unsupported_types_are_ignored_with_a_warning(string data, string label)
    {
        var result = Parse(Header, $"[{Key}]", "\"a\"=" + data, "\"b\"=dword:00000001");

        Assert.False(result.HasErrors);
        Assert.Equal("b", Assert.Single(result.Operations).Name);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal(3, warning.Line);
        Assert.Contains(label, warning.Message);
    }

    [Theory]
    [InlineData("\"a\"=dword:xyz", "donnée DWORD invalide")]
    [InlineData("\"a\"=dword:123456789", "donnée DWORD invalide")]
    [InlineData("\"a\"=dword:", "donnée DWORD invalide")]
    [InlineData("\"a\"=dword:00000001 suite", "texte inattendu après la donnée DWORD")]
    [InlineData("\"a\"=\"abc", "guillemet fermant manquant")]
    [InlineData("\"abc=1", "guillemet fermant manquant")]
    [InlineData("abc=\"x\"", "nom de valeur attendu")]
    [InlineData("\"a\" \"b\"", "signe « = » attendu")]
    [InlineData("\"a\"=", "donnée manquante")]
    [InlineData("\"a\"=valeur", "donnée non reconnue")]
    [InlineData("\"a\"=\"b\" c", "texte inattendu après la donnée")]
    [InlineData("\"a\"=- c", "texte inattendu après la donnée")]
    [InlineData("\"a\"=hex(zz):00", "type de valeur inconnu")]
    [InlineData("\"a\"=hexa:00", "type de valeur inconnu")]
    [InlineData("\"a\"=hex(2)", "« : » manquant")]
    [InlineData("\"a\"=hex:01,zz", "octet hexadécimal invalide")]
    [InlineData("\"a\"=hex:123", "octet hexadécimal invalide")]
    [InlineData("\"a\"=hex:01 02", "texte inattendu après les données hexadécimales")]
    [InlineData("\"a\"=hex(4):01,00", "4 octets attendus, 2 trouvé(s)")]
    [InlineData("\"a\"=hex(b):01,00,00,00", "8 octets attendus, 4 trouvé(s)")]
    [InlineData("\"a\"=hex(2):41,00,42", "nombre d'octets impair")]
    public void Invalid_values_are_reported_with_their_line(string line, string message)
    {
        var result = Parse(Header, string.Empty, $"[{Key}]", line, "\"ok\"=dword:00000001");

        Assert.True(result.HasErrors);
        var error = Assert.Single(result.Errors);
        Assert.Equal(4, error.Line);
        Assert.Contains(message, error.Message);
        Assert.StartsWith("Ligne 4 : ", error.ToString());
        Assert.Equal("ok", Assert.Single(result.Operations).Name);
    }

    [Theory]
    [InlineData(@"[HKEY_CURRENT_USER\Software\X", "crochet fermant")]
    [InlineData(@"[HKEY_CURRENT_USER\Software\X] suite", "texte inattendu après le nom de clé")]
    [InlineData("[]", "nom de clé vide")]
    [InlineData("[-]", "nom de clé vide")]
    public void Invalid_sections_are_reported_with_their_line(string line, string message)
    {
        var result = Parse(Header, line);

        var error = Assert.Single(result.Errors);
        Assert.Equal(2, error.Line);
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void Values_outside_a_section_are_errors()
    {
        var result = Parse(Header, "\"a\"=dword:00000001", @"[-HKEY_CURRENT_USER\Software\Old]", "\"b\"=dword:00000001");

        Assert.Equal([2, 4], result.Errors.Select(e => e.Line));
        Assert.Contains("en dehors de toute section", result.Errors.First().Message);
        Assert.Contains("ligne 3", result.Errors.Last().Message);
        Assert.Equal(RegistryOperationKind.DeleteKey, Assert.Single(result.Operations).Kind);
    }

    [Fact]
    public void Missing_header_is_an_error_but_parsing_continues()
    {
        var result = Parse($"[{Key}]", "\"a\"=dword:00000001");

        Assert.Equal(RegFileFormat.Unknown, result.Format);
        var error = Assert.Single(result.Errors);
        Assert.Equal(1, error.Line);
        Assert.Contains("en-tête attendu", error.Message);
        Assert.Single(result.Operations);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \r\n\r\n ")]
    public void Empty_file_is_an_error(string text)
    {
        var result = RegFileParser.Parse(text);

        var error = Assert.Single(result.Errors);
        Assert.Equal(1, error.Line);
        Assert.Contains("fichier vide", error.Message);
        Assert.Empty(result.Operations);
    }

    [Fact]
    public void Error_in_a_continued_value_reports_its_first_line()
    {
        var result = Parse(Header, $"[{Key}]", "\"a\"=hex:01,\\", "  zz", "\"b\"=dword:00000001");

        var error = Assert.Single(result.Errors);
        Assert.Equal(3, error.Line);
        Assert.Equal("b", Assert.Single(result.Operations).Name);
    }

    [Fact]
    public void Continuation_at_end_of_file_is_an_error()
    {
        var result = Parse(Header, $"[{Key}]", "\"a\"=hex:01,\\");

        var error = Assert.Single(result.Errors);
        Assert.Equal(3, error.Line);
        Assert.Contains("continuation", error.Message);
    }

    [Fact]
    public void Every_error_is_reported()
    {
        var result = Parse(Header, $"[{Key}]", "\"a\"=dword:zz", "\"b\"=\"ok\"", "\"c\"=hex:zz", "x", "[");

        Assert.Equal([3, 5, 6, 7], result.Errors.Select(e => e.Line));
        Assert.Equal("b", Assert.Single(result.Operations).Name);
    }

    [Fact]
    public void Too_many_errors_stop_the_analysis()
    {
        var lines = new List<string> { Header, $"[{Key}]" };
        lines.AddRange(Enumerable.Repeat("x", 300));

        var result = Parse([.. lines]);

        Assert.Equal(201, result.Diagnostics.Count);
        Assert.Contains("trop d'erreurs", result.Diagnostics[^1].Message);
    }

    [Fact]
    public void Many_warnings_do_not_refuse_the_file()
    {
        var result = Parse([Header, $"[{Key}]", .. Enumerable.Range(0, 150).Select(i => $"\"v{i}\"=\"C:\\Program Files\\App\"")]);

        Assert.False(result.HasErrors);
        Assert.Equal(150, result.Operations.Count);
        Assert.Equal(201, result.Diagnostics.Count);
        Assert.Equal("et 100 autres avertissements.", result.Diagnostics[^1].Message);
    }

    /// <summary>Une valeur de 1 Mo, sur 40 000 lignes : une analyse qui relit tout à chaque ligne demanderait des minutes.</summary>
    [Fact]
    public void Large_binary_value_is_read_quickly()
    {
        var bytes = string.Join(',', Enumerable.Repeat("5c", 25));
        var watch = Stopwatch.StartNew();
        var result = Parse([Header, $"[{Key}]", $"\"a\"=hex:{bytes},\\", .. Enumerable.Repeat($"  {bytes},\\", 39_998), "  " + bytes, "\"b\"=dword:00000001"]);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(2, result.Operations.Count);
        Assert.Equal(3 * 25 * 40_000 - 1, result.Operations[0].Data!.Length);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Continuation_mark_alone_on_its_line_continues()
    {
        var result = Parse(Header, $"[{Key}]", "\"a\"=hex:01,\\", "  \\", "  02");

        Assert.Empty(result.Diagnostics);
        Assert.Equal("01,02", Assert.Single(result.Operations).Data);
    }

    [Fact]
    public void Writer_output_round_trips()
    {
        const string machine = @"HKLM\SOFTWARE\Ntlike\AllerRetour";
        var operations = new List<RegistryOperation>
        {
            RegistryOperation.SetString(machine, "Texte", "Bonjour « monde » \\ \"cité\" \u65E5\u672C"),
            RegistryOperation.SetString(machine, null, "valeur par défaut"),
            RegistryOperation.SetString(machine, "Nom \"cité\" \\ barre", "x"),
            RegistryOperation.SetString(machine, "Lignes", "ligne 1\r\nligne 2"),
            RegistryOperation.SetString(machine, "Nul", "a\0b"),
            RegistryOperation.SetString(machine, "Expand", @"%SystemRoot%\System32", RegistryValueType.ExpandString),
            RegistryOperation.SetString(machine, "ExpandVide", string.Empty, RegistryValueType.ExpandString),
            RegistryOperation.SetString(machine, "Multi", "un\ndeux\n\ntrois", RegistryValueType.MultiString),
            RegistryOperation.SetString(machine, "MultiVide", string.Empty, RegistryValueType.MultiString),
            RegistryOperation.SetDword(machine, "Dword", 0xdeadbeef),
            new() { Key = machine, Name = "Negatif", Type = RegistryValueType.DWord, Data = "-1" },
            new() { Key = machine, Name = "Qword", Type = RegistryValueType.QWord, Data = "0x0123456789abcdef" },
            new() { Key = machine, Name = "Binaire", Type = RegistryValueType.Binary, Data = Convert.ToHexString(Enumerable.Range(0, 200).Select(i => (byte)i).ToArray()) },
            new() { Key = machine, Name = "BinaireVide", Type = RegistryValueType.Binary, Data = string.Empty },
            new() { Key = machine, Name = "Aucun", Type = RegistryValueType.None, Data = "00,01" },
            RegistryOperation.DeleteValue(machine, "Ancienne"),
            new() { Kind = RegistryOperationKind.DeleteValue, Key = machine, Name = null },
            RegistryOperation.DeleteKey(@"HKCU\Software\Ntlike\Obsolete"),
            RegistryOperation.SetDword(@"HKCU\Software\Ntlike\Obsolete", "Recree", 1),
            new() { Kind = RegistryOperationKind.CreateKey, Key = @"HKCU\Software\Ntlike\Vide" },
            RegistryOperation.SetDword(@"HKU\.DEFAULT\Control Panel\Accessibility", "Flags", 0),
            RegistryOperation.SetString(@"HKCR\.ntlike", null, "ntlikefile"),
        };

        var text = RegFileWriter.Write(operations);
        var result = RegFileParser.Parse(text);

        Assert.Contains(",\\\r\n  ", text);
        Assert.Equal(RegFileFormat.Regedit5, result.Format);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(operations.Select(Canonical), result.Operations.Select(Canonical));
    }

    private static RegFileParseResult Parse(params string[] lines) => RegFileParser.Parse(string.Join("\r\n", lines));

    private static (RegistryOperationKind Kind, string Key, string? Name, RegistryValueType? Type, string? Data) Canonical(RegistryOperation operation)
    {
        var name = string.IsNullOrEmpty(operation.Name) ? null : operation.Name;
        if (operation.Kind != RegistryOperationKind.SetValue)
        {
            return (operation.Kind, RegFileWriter.FullKey(operation.Key), operation.Kind == RegistryOperationKind.DeleteValue ? name : null, null, null);
        }

        var data = operation.Data ?? string.Empty;
        var canonical = operation.Type switch
        {
            RegistryValueType.DWord => RegFileWriter.ParseDword(data).ToString(CultureInfo.InvariantCulture),
            RegistryValueType.QWord => RegFileWriter.ParseQword(data).ToString(CultureInfo.InvariantCulture),
            RegistryValueType.Binary or RegistryValueType.None => Convert.ToHexString(RegFileWriter.ParseBinary(data)),
            RegistryValueType.MultiString => data.Replace("\r\n", "\n", StringComparison.Ordinal),
            _ => data,
        };
        return (operation.Kind, RegFileWriter.FullKey(operation.Key), name, operation.Type, canonical);
    }
}
