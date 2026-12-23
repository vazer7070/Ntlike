using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using static Ntlike.Core.Tests.Execution.TestPlans;

namespace Ntlike.Core.Tests.Execution;

public sealed class DismOutputTests
{
    [Theory]
    [InlineData("[==========================100.0%==========================]", 100.0)]
    [InlineData("[===                        5.5%                           ]", 5.5)]
    [InlineData("  [==   10,5%   ]  ", 10.5)]
    [InlineData("[ 42% ]", 42.0)]
    [InlineData("[=== 150.0% ===]", 100.0)]
    public void Progress_lines_give_a_percentage(string line, double expected) =>
        Assert.Equal(expected, DismOutput.TryParseProgress(line));

    [Theory]
    [InlineData("")]
    [InlineData("Image Version: 10.0.26100.1")]
    [InlineData("[==== ]")]
    [InlineData("Progression 42%")]
    public void Other_lines_are_not_progress(string line) => Assert.Null(DismOutput.TryParseProgress(line));

    [Theory]
    [InlineData("Error: 0x800f081f", "0x800f081f")]
    [InlineData("  Erreur : 0x80070005", "0x80070005")]
    [InlineData("ERROR: 87", "87")]
    [InlineData("Error: -2146498529", "-2146498529")]
    public void Error_lines_give_the_code(string line, string expected) => Assert.Equal(expected, DismOutput.TryParseErrorCode(line));

    [Theory]
    [InlineData("")]
    [InlineData("The operation completed successfully.")]
    [InlineData("Error code is in the log")]
    public void Other_lines_have_no_error_code(string line) => Assert.Null(DismOutput.TryParseErrorCode(line));
}

public sealed class PlanScopesTests
{
    private static readonly List<PlanStep> Steps =
    [
        Step("prep"),
        Open("mount", "image", []),
        Open("hives", "ruches", []),
        Step("registry"),
        Close("unload", "ruches"),
        Step("components"),
        Close("unmount", "image"),
        Step("iso"),
    ];

    [Fact]
    public void Open_scopes_are_listed_from_outermost_to_innermost()
    {
        Assert.Empty(PlanScopes.OpenScopesBefore(Steps, 0));
        Assert.Empty(PlanScopes.OpenScopesBefore(Steps, 1));
        Assert.Equal(["mount"], PlanScopes.OpenScopesBefore(Steps, 2).Select(s => s.Id));
        Assert.Equal(["mount", "hives"], PlanScopes.OpenScopesBefore(Steps, 3).Select(s => s.Id));
        Assert.Equal(["mount", "hives"], PlanScopes.OpenScopesBefore(Steps, 4).Select(s => s.Id));
        Assert.Equal(["mount"], PlanScopes.OpenScopesBefore(Steps, 5).Select(s => s.Id));
        Assert.Empty(PlanScopes.OpenScopesBefore(Steps, 7));
        Assert.Empty(PlanScopes.OpenScopesBefore(Steps, Steps.Count));
        Assert.Throws<ArgumentOutOfRangeException>(() => PlanScopes.OpenScopesBefore(Steps, Steps.Count + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PlanScopes.OpenScopesBefore(Steps, -1));
    }

    [Fact]
    public void Step_lookup_is_exact_then_case_insensitive_when_unambiguous()
    {
        var steps = new List<PlanStep> { Step("Alpha"), Step("alpha"), Step("Beta") };

        Assert.Equal(0, PlanScopes.IndexOf(steps, "Alpha"));
        Assert.Equal(1, PlanScopes.IndexOf(steps, "alpha"));
        Assert.Equal(-1, PlanScopes.IndexOf(steps, "ALPHA"));
        Assert.Equal(2, PlanScopes.IndexOf(steps, "BETA"));
        Assert.Equal(-1, PlanScopes.IndexOf(steps, "gamma"));
    }

    [Fact]
    public void Safe_resume_point_is_the_outermost_opening_step()
    {
        var plan = Plan([.. Steps]);

        Assert.Equal("mount", PlanScopes.SafeResumeStepId(plan, "components"));
        Assert.Equal("mount", PlanScopes.SafeResumeStepId(plan, "registry"));
        Assert.Equal("mount", PlanScopes.SafeResumeStepId(plan, "mount"));
        Assert.Equal("iso", PlanScopes.SafeResumeStepId(plan, "iso"));
        Assert.Equal("prep", PlanScopes.SafeResumeStepId(plan, "PREP"));
        Assert.Throws<ArgumentException>(() => PlanScopes.SafeResumeStepId(plan, "absent"));
    }
}

public sealed class SecretMaskerTests
{
    [Theory]
    [InlineData("net use \\\\srv\\c /user:admin /password:Secr3t", "net use \\\\srv\\c /user:admin /password:********")]
    [InlineData("outil.exe -Token abc123 -x", "outil.exe -Token ******** -x")]
    [InlineData("outil --api-key=abc123", "outil --api-key=********")]
    [InlineData("/Password:\"mot de passe\" /x", "/Password:******** /x")]
    [InlineData("password=abc; user=x", "password=********; user=x")]
    [InlineData("{ \"token\": \"abc123\" }", "{ \"token\": ******** }")]
    [InlineData("ConvertTo-SecureString 'abc' -AsPlainText", "ConvertTo-SecureString '********' -AsPlainText")]
    [InlineData("ConvertTo-SecureString -String \"abc\"", "ConvertTo-SecureString -String '********'")]
    [InlineData("rien de secret ici", "rien de secret ici")]
    [InlineData("Refus (NTL-SECRET-001 : Mot de passe, secret=abc)", "Refus (NTL-SECRET-001 : Mot de passe, secret=********")]
    public void Usual_secret_forms_are_masked(string text, string expected) =>
        Assert.Equal(expected, SecretMasker.Default.Apply(text));

    [Fact]
    public void Known_secrets_are_masked_longest_first()
    {
        var masker = new SecretMasker(["abc", "abcdef", string.Empty]);

        Assert.Equal("x ******** y ********", masker.Apply("x abcdef y abc"));
        Assert.Equal(string.Empty, masker.Apply(null));
        Assert.Equal(string.Empty, masker.Apply(string.Empty));
    }

    [Theory]
    [InlineData(@"Copier \tmp\un\Media\a b.iso → \srv\depot\x", "Copier /tmp/un/Media/a b.iso → /srv/depot/x")]
    [InlineData(@"\tmp\un", "/tmp/un")]
    [InlineData(@"« \tmp\un\Output » écrit ; HKLM\SOFTWARE\Test", @"« /tmp/un/Output » écrit ; HKLM\SOFTWARE\Test")]
    [InlineData(@"\tmp\un\x vers \\srv\partage\y", @"/tmp/un/x vers \\srv\partage\y")]
    [InlineData(@"\tmp\unautre et C:\tmp\un\x et \Windows\Temp", @"\tmp\unautre et C:\tmp\un\x et \Windows\Temp")]
    public void Paths_of_a_Linux_computer_are_written_as_typed_there(string text, string expected) =>
        Assert.Equal(expected, SecretMasker.Default.WithLocalPaths("/tmp/un/", "/tmp/un/Output", @"\srv\depot", null).Apply(text));

    [Fact]
    public void Windows_paths_are_never_rewritten()
    {
        Assert.Same(SecretMasker.Default, SecretMasker.Default.WithLocalPaths(@"C:\NTLike", @"\\serveur\partage", null, string.Empty));

        var plan = new BuildPlan { Title = "Essai", Layout = new WorkspaceLayout(@"C:\NTLike"), Steps = [] };
        Assert.Same(SecretMasker.Default, SecretMasker.Default.WithLocalPaths(plan));
    }

    [Theory]
    [InlineData("DefaultPassword", true)]
    [InlineData("AdminPwd", true)]
    [InlineData("ApiToken", true)]
    [InlineData("client_secret", true)]
    [InlineData("AllowTelemetry", false)]
    [InlineData(null, false)]
    public void Sensitive_names_are_recognised(string? name, bool expected) =>
        Assert.Equal(expected, SecretMasker.IsSensitiveName(name));
}

public sealed class TextFileEncodingsTests
{
    [Fact]
    public void Bytes_include_the_expected_preamble()
    {
        Assert.Equal("é"u8.ToArray(), TextFileEncodings.GetBytes("é", TextFileEncoding.Utf8));
        Assert.Equal([0xEF, 0xBB, 0xBF, .. "é"u8.ToArray()], TextFileEncodings.GetBytes("é", TextFileEncoding.Utf8Bom));
        Assert.Equal([0xFF, 0xFE, 0xE9, 0x00], TextFileEncodings.GetBytes("é", TextFileEncoding.Utf16LeBom));
        Assert.Equal("abc"u8.ToArray(), TextFileEncodings.GetBytes("abc", TextFileEncoding.Ascii));
        Assert.Equal([0xEF, 0xBB, 0xBF], TextFileEncodings.GetBytes(string.Empty, TextFileEncoding.Utf8Bom));
    }

    [Fact]
    public void Ascii_rejects_other_characters_with_a_precise_message()
    {
        var error = Assert.Throws<InvalidDataException>(() => TextFileEncodings.GetBytes("ab\r\nçd", TextFileEncoding.Ascii, @"C:\x.cmd"));

        Assert.Equal("Le contenu destiné à « C:\\x.cmd » contient le caractère non ASCII « ç » (index 4) : l'encodage ASCII est impossible.", error.Message);
        TextFileEncodings.EnsureEncodable("é", TextFileEncoding.Utf8);
        Assert.Throws<InvalidDataException>(() => TextFileEncodings.EnsureEncodable("é", TextFileEncoding.Ascii));
    }

    [Fact]
    public void Lone_surrogates_cannot_be_encoded()
    {
        Assert.Throws<InvalidDataException>(() => TextFileEncodings.GetBytes("a\uD800b", TextFileEncoding.Utf8));
    }

    [Fact]
    public void Every_encoding_has_a_french_name_and_a_strict_encoder()
    {
        foreach (var encoding in Enum.GetValues<TextFileEncoding>())
        {
            Assert.False(string.IsNullOrWhiteSpace(TextFileEncodings.DisplayName(encoding)));
            Assert.NotNull(TextFileEncodings.Get(encoding));
        }

        Assert.Equal("UTF-16 LE avec BOM", TextFileEncodings.DisplayName(TextFileEncoding.Utf16LeBom));
    }
}

public sealed class ActionTextTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(3010, "3010")]
    [InlineData(-1, "0xFFFFFFFF (-1)")]
    [InlineData(unchecked((int)0x800F081F), "0x800F081F (-2146498529)")]
    [InlineData(0x10000, "0x00010000 (65536)")]
    public void Exit_codes_show_hresults_in_hexadecimal(int code, string expected) =>
        Assert.Equal(expected, ActionText.ExitCode(code));

    [Fact]
    public void Durations_counts_and_lines_are_readable()
    {
        Assert.Equal("0,4 s", ActionText.Duration(TimeSpan.FromMilliseconds(420)));
        Assert.Equal("2 min 05 s", ActionText.Duration(TimeSpan.FromSeconds(125)));
        Assert.Equal("1 h 05 min", ActionText.Duration(TimeSpan.FromMinutes(65)));
        Assert.Equal("1 étape", ActionText.Count(1, "étape", "étapes"));
        Assert.Equal("0 étape", ActionText.Count(0, "étape", "étapes"));
        Assert.Equal("2 étapes", ActionText.Count(2, "étape", "étapes"));
        Assert.Equal(["a", "b", "", "c"], ActionText.SplitLines("a\r\nb\n\rc\n"));
        Assert.Empty(ActionText.SplitLines(string.Empty));
        Assert.Equal("a b", ActionText.OneLine(" a\r\nb "));
    }

    [Fact]
    public void Command_lines_quote_the_program_when_needed()
    {
        Assert.Equal("dism.exe /Get-WimInfo", ActionText.CommandLineText(new RunProcessAction("dism.exe", "/Get-WimInfo")));
        Assert.Equal("\"C:\\Program Files\\x.exe\"", ActionText.CommandLineText(new RunProcessAction(@"C:\Program Files\x.exe", string.Empty)));
        Assert.Equal("x.exe", ActionText.ProgramName(@"C:\Program Files\x.exe"));
        Assert.Equal("Exécuter x.exe", ActionText.Title(new RunProcessAction(@"C:\Program Files\x.exe", string.Empty)));
        Assert.Equal("Titre sur une ligne", ActionText.Title(new CreateDirectoryAction(@"C:\x") { Description = "Titre\nsur une ligne" }));
    }
}

public sealed class RegistryOperationCheckTests
{
    [Fact]
    public void Valid_operations_have_no_problem()
    {
        var valid = new[]
        {
            RegistryOperation.SetDword(@"HKLM\X", "A", 1),
            new RegistryOperation { Key = @"HKEY_LOCAL_MACHINE\X", Name = "B", Data = "0xFFFFFFFF" },
            new RegistryOperation { Key = @"HKCU\X", Name = "C", Data = "-1" },
            new RegistryOperation { Key = @"HKU\X", Name = "D", Type = RegistryValueType.QWord, Data = "0x1122334455667788" },
            new RegistryOperation { Key = @"HKCR\X", Name = "E", Type = RegistryValueType.Binary, Data = "01 ff,10" },
            RegistryOperation.SetString(@"HKCC\X", "F", "texte\r\nmultiligne"),
            RegistryOperation.DeleteKey(@"HKLM\X\Y"),
            new RegistryOperation { Kind = RegistryOperationKind.DeleteValue, Key = @"HKLM\X", Name = "G" },
        };

        Assert.All(valid, op => Assert.Null(RegistryOperationCheck.Problem(op)));
        Assert.Null(RegistryOperationCheck.FirstProblem(valid, SecretMasker.Default));
    }

    [Theory]
    [InlineData(@"HKXX\X", RegistryValueType.DWord, "1", "racine de registre inconnue (HKLM, HKCU, HKCR, HKU ou HKCC attendue)")]
    [InlineData(" ", RegistryValueType.DWord, "1", "clé de registre vide")]
    [InlineData(@"HKLM\X", RegistryValueType.DWord, "4294967296", "donnée DWORD invalide : entier décimal (de -2147483648 à 4294967295) ou hexadécimal 0x… attendu")]
    [InlineData(@"HKLM\X", RegistryValueType.DWord, "", "donnée DWORD invalide : entier décimal (de -2147483648 à 4294967295) ou hexadécimal 0x… attendu")]
    [InlineData(@"HKLM\X", RegistryValueType.QWord, "0xZZ", "donnée QWORD invalide : entier décimal ou hexadécimal 0x… sur 64 bits attendu")]
    [InlineData(@"HKLM\X", RegistryValueType.Binary, "0g", "données binaires invalides : octets hexadécimaux attendus (ex. 01,ff)")]
    [InlineData(@"HKLM\X", RegistryValueType.None, "abc", "données binaires invalides : octets hexadécimaux attendus (ex. 01,ff)")]
    public void Invalid_operations_are_explained_in_french(string key, RegistryValueType type, string data, string expected) =>
        Assert.Equal(expected, RegistryOperationCheck.Problem(new RegistryOperation { Key = key, Name = "V", Type = type, Data = data }));

    [Fact]
    public void First_problem_names_the_operation_and_masks_sensitive_data()
    {
        var operations = new[]
        {
            RegistryOperation.SetDword(@"HKLM\X", "A", 1),
            new RegistryOperation { Key = @"HKLM\Winlogon", Name = "DefaultPassword", Data = "Secr3t" },
        };

        Assert.Equal(
            @"opération de registre n° 2 invalide (HKLM\Winlogon\DefaultPassword = ******** (DWord)) : donnée DWORD invalide : entier décimal (de -2147483648 à 4294967295) ou hexadécimal 0x… attendu.",
            RegistryOperationCheck.FirstProblem(operations, SecretMasker.Default));
    }
}

public sealed class DismPatternMatcherTests
{
    private const string Image = @"C:\NTLike\Mount\Install";

    [Fact]
    public void Patterns_are_trimmed_deduplicated_and_empty_ones_dropped()
    {
        Assert.Equal(["a*", "B"], DismPatternMatcher.NormalizePatterns([" a* ", "", "  ", "A*", "B", "b"]));
        Assert.Empty(DismPatternMatcher.NormalizePatterns(null));
    }

    [Fact]
    public void Unmatched_patterns_are_reported()
    {
        var action = new RemoveCapabilitiesAction(Image, ["App.*", "Absent.*", "Media.*", "App.StepsRecorder"]);
        var matches = DismPatternMatcher.Match(action, [new CapabilityInfo { Name = "App.StepsRecorder~~~~0.0.1.0", State = InstallState.Installed }]);

        Assert.Equal(["Absent.*", "Media.*"], matches.UnmatchedPatterns);
    }

    [Fact]
    public void Each_item_is_matched_once_with_its_first_pattern()
    {
        var action = new RemoveProvisionedAppxAction(Image, ["*Bing*", "Microsoft.*"]);
        var packages = new[]
        {
            new AppxPackageInfo { DisplayName = "Microsoft.BingNews", PackageName = "Microsoft.BingNews_1_x64" },
            new AppxPackageInfo { DisplayName = "Microsoft.BingNews", PackageName = "Microsoft.BingNews_1_x64" },
            new AppxPackageInfo { DisplayName = "Microsoft.Todos", PackageName = "Microsoft.Todos_2_x64" },
        };

        Assert.Equal(
            [new DismPatternMatch("Microsoft.BingNews_1_x64", "Microsoft.BingNews", "*Bing*"), new DismPatternMatch("Microsoft.Todos_2_x64", "Microsoft.Todos", "Microsoft.*")],
            DismPatternMatcher.Match(action, packages));
    }

    [Fact]
    public void Square_brackets_are_literal_characters()
    {
        var action = new RemoveProvisionedAppxAction(Image, ["Nom[1]"]);
        var packages = new[]
        {
            new AppxPackageInfo { DisplayName = "Nom1", PackageName = "Nom1_1" },
            new AppxPackageInfo { DisplayName = "Nom[1]", PackageName = "Nom[1]_1" },
        };

        Assert.Equal(["Nom[1]_1"], DismPatternMatcher.Match(action, packages).Select(m => m.Name));
    }

    [Fact]
    public void Removal_arguments_follow_the_workspace_conventions()
    {
        var layout = new WorkspaceLayout(@"D:\Atelier NTLike");

        var arguments = DismPatternMatcher.RemoveArguments(new RemovePackagesAction(Image, ["x"]), "Paquet~31bf3856ad364e35~amd64~~1.0", layout);

        Assert.Equal(
            $@"/Image:""{Image}"" /Remove-Package /PackageName:""Paquet~31bf3856ad364e35~amd64~~1.0"" /English /LogPath:""D:\Atelier NTLike\Logs\dism.log"" /ScratchDir:""D:\Atelier NTLike\Scratch""",
            arguments);
        Assert.Equal("applications provisionnées", DismPatternMatcher.KindLabel(new RemoveProvisionedAppxAction(Image, [])));
        Assert.Equal("pilotes", DismPatternMatcher.KindLabel(new RemoveDriversAction(Image, [])));
    }
}

public sealed class PowerShellCodeTests
{
    [Theory]
    [InlineData("simple", "'simple'")]
    [InlineData("l'apostrophe", "'l''apostrophe'")]
    [InlineData("typo ’ ‘", "'typo ’’ ‘‘'")]
    [InlineData("$env:x `y`", "'$env:x `y`'")]
    [InlineData("", "''")]
    [InlineData(null, "''")]
    [InlineData("a\r\nb\tc", "\"a`r`nb`tc\"")]
    [InlineData("guillemet \" $x\n", "\"guillemet `\" `$x`n\"")]
    [InlineData("bip\u0007", "\"bip$([char]0x0007)\"")]
    public void Literals_use_single_quotes_unless_control_characters_need_escapes(string? value, string expected) =>
        Assert.Equal(expected, PowerShellCode.Literal(value));

    [Fact]
    public void Comments_and_help_text_stay_on_one_line()
    {
        Assert.Equal("a b c", PowerShellCode.CommentText("a\r\nb\tc"));
        Assert.Equal("fin # > du bloc", PowerShellCode.HelpText("fin #> du bloc"));
    }

    [Theory]
    [InlineData("a\r\nb", "CrLf")]
    [InlineData("a\nb\n", "Lf")]
    [InlineData("a\r\nb\n", "Mixed")]
    [InlineData("a\rb", "Mixed")]
    [InlineData("ab", "None")]
    public void New_line_styles_are_detected(string text, string expected) =>
        Assert.Equal(Enum.Parse<NewLineStyle>(expected), PowerShellCode.DetectNewLines(text));

    [Theory]
    [InlineData("ligne\n'@\nfin")]
    [InlineData("ligne\n   '@ indenté")]
    [InlineData("ligne\n’@ typographique")]
    [InlineData("bip\u0007")]
    [InlineData("\uFEFFbom")]
    [InlineData("a\r\nb\nc")]
    public void Here_strings_are_refused_when_they_cannot_be_exact(string text) =>
        Assert.Null(PowerShellCode.HereStringLines(text, PowerShellCode.DetectNewLines(text)));

    [Fact]
    public void Here_strings_keep_lines_and_tabs()
    {
        Assert.Equal(["a\tb", "@' au milieu '@", string.Empty], PowerShellCode.HereStringLines("a\tb\n@' au milieu '@\n", NewLineStyle.Lf));
        Assert.Equal(["un", "deux"], PowerShellCode.HereStringLines("un\r\ndeux", NewLineStyle.CrLf));
    }

    [Fact]
    public void Base64_is_split_in_76_character_lines()
    {
        var lines = PowerShellCode.Base64Lines(new byte[100]);

        Assert.Equal([76, 60], lines.Select(l => l.Length));
        Assert.Equal(new byte[100], Convert.FromBase64String(string.Concat(lines)));
        Assert.Equal([string.Empty], PowerShellCode.Base64Lines([]));
        Assert.Equal("@(0, 3010)", PowerShellCode.IntArray([0, 3010]));
        Assert.Equal("@('a', 'l''b')", PowerShellCode.StringArray(["a", "l'b"]));
        Assert.Equal("$true", PowerShellCode.Bool(true));
        Assert.Equal(Encoding.UTF8.GetBytes("é"), Convert.FromBase64String(PowerShellCode.Base64Lines(Encoding.UTF8.GetBytes("é"))[0]));
    }
}

public sealed class RecordingSecretResolverTests
{
    [Fact]
    public void Resolved_values_are_recorded_once_in_resolution_order()
    {
        var environment = new Dictionary<string, string?> { ["NTL_JETON"] = "jeton-42", ["NTL_VIDE"] = string.Empty };
        var recorder = new RecordingSecretResolver(new Security.SecretResolver(environment: name => environment.GetValueOrDefault(name)));

        Assert.Equal("Secr3t!", recorder.Resolve(Security.SecretValue.FromPlain("Secr3t!"), "Mot de passe"));
        Assert.Equal("jeton-42", recorder.Resolve(Security.SecretValue.FromEnvironment("NTL_JETON"), "Jeton"));
        Assert.Equal("Secr3t!", recorder.Resolve(Security.SecretValue.FromPlain("Secr3t!"), "Mot de passe (bis)"));
        Assert.Null(recorder.Resolve(null, "Absent"));
        Assert.Null(recorder.Resolve(Security.SecretValue.FromPlain(string.Empty), "Vide"));

        Assert.Equal(["Secr3t!", "jeton-42"], recorder.Values);
        var masker = new SecretMasker(recorder.Values);
        Assert.Equal("net use \\\\srv\\c$ ******** /user:admin (********)", masker.Apply("net use \\\\srv\\c$ Secr3t! /user:admin (jeton-42)"));
    }

    [Fact]
    public void Resolution_failures_propagate_without_recording()
    {
        var recorder = new RecordingSecretResolver(new Security.SecretResolver(environment: _ => null));

        Assert.Throws<Security.SecretResolutionException>(() => recorder.Resolve(Security.SecretValue.FromEnvironment("NTL_ABSENTE"), "Jeton"));
        Assert.Empty(recorder.Values);
        Assert.Throws<ArgumentNullException>(() => new RecordingSecretResolver(null!));
    }
}
