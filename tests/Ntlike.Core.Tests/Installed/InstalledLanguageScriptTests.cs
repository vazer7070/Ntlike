using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ntlike.Core.Installed;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Dism.Planning;
using Ntlike.Core.Tests.Languages;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Media.Usb;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Installed;

/// <summary>Langues d'un ordinateur simulé : sources, langue par défaut, comptes, retraits, puis comparaison à nouveau.</summary>
public sealed partial class InstalledLanguageScriptTests
{
    internal const string Packages = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages\";

    private const string Welcome = @"HKU\.DEFAULT\Control Panel\International";

    /// <summary>Windows 11 français, avec un compte ouvert.</summary>
    private static InstalledSandbox French(params string[] others)
    {
        var pc = new InstalledSandbox();
        foreach (var tag in others.Prepend("fr-FR"))
        {
            pc.Number($"{Packages}Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~{tag}~10.0.26100.1", "CurrentState", 112);
        }

        pc.Text("ESSAI", "Interface", "fr-FR");
        pc.Text(@"SYSTEM\CurrentControlSet\Control\Nls\Language", "Default", "040c");
        pc.Text(Welcome, "LocaleName", "fr-FR");
        pc.Text(@"NTLIKE_INSTALLED_USER\Control Panel\International", "LocaleName", "fr-FR");
        pc.CreateFile(@"Users\Default\NTUSER.DAT");
        const string sid = "S-1-5-21-1-2-3-1001";
        pc.Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid, "ProfileImagePath", @"C:\Users\alice");
        pc.Key($@"HKU\{sid}\Software");
        pc.Text($@"HKU\{sid}\Control Panel\International", "LocaleName", "fr-FR");
        foreach (var tag in new[] { "fr-FR", "de-DE" })
        {
            foreach (var kind in new[] { "Basic", "OCR", "Speech", "TextToSpeech", "Handwriting" })
            {
                pc.Add("capabilities", new JsonObject { ["Name"] = $"Language.{kind}~~~{tag}~0.0.1.0", ["State"] = tag == "fr-FR" ? "Installed" : "NotPresent" });
            }
        }

        return pc;
    }

    private static Preset German(params string[] sources)
    {
        var preset = new Preset { Name = "Poste" };
        preset.Languages.Add = ["de-DE"];
        preset.Languages.Features = [LanguageFeature.Basic];
        preset.Languages.Default = "de-DE";
        preset.Languages.Sources = [.. sources];
        return preset;
    }

    private static string[] Lines(InstalledComparison comparison) => [.. comparison.Differences.Select(d => $"{d.Name}|{d.Kind}|{d.Expected}|{d.Actual}")];

    [UnixPowerShellFact]
    public void AComparison_NamesWhatIsMissing_WhatIsTooMuch_AndTheDefault_WithoutWriting()
    {
        using var pc = French("es-ES");
        var preset = German();
        preset.Languages.Remove = ["es-ES"];

        var found = pc.Compare(preset);

        Assert.Equal(
            [
                "Allemand (Allemagne) (de-DE)|Missing||", "Allemand (Allemagne) : saisie et orthographe|Missing||",
                "Langue du système|Different|de-DE|fr-FR", "Programmes non Unicode|Different|de-DE|fr-FR",
                "Langue de l'écran d'accueil|Different|de-DE|fr-FR", "Langue des nouveaux comptes|Different|de-DE|fr-FR",
                "es-ES|Present||",
            ],
            Lines(found));
        Assert.DoesNotContain("langue", pc.Calls, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Langue de alice|Different|de-DE|fr-FR", Lines(pc.Compare(preset, "-Users")));
        Assert.True(pc.Compare(new Preset { Name = "Poste" }).IsCompliant);
    }

    [UnixPowerShellTheory]
    [InlineData("langues")]
    [InlineData("langues.iso")]
    public void ALanguageOfASource_IsAdded_MadeTheDefault_AndTheComputerIsThenCompliant(string name)
    {
        using var pc = French("es-ES");
        var source = pc.CreateSource(name, @"LanguagesAndOptionalFeatures\" + LanguageFiles.Pack("de-DE"), @"LanguagesAndOptionalFeatures\" + LanguageFiles.Feature("Basic", "de-DE") + ".cab");
        var preset = German(source);
        preset.Languages.Remove = ["es-*"];
        var marker = pc.PathOf("ajouts");

        var run = pc.Run(preset, "Apply", $"-Section languages -Report -Marker '{marker}'");

        Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
        Assert.Equal(
            [
                (ReportStatus.Added, "Allemand (Allemagne) (de-DE)"), (ReportStatus.Added, "Allemand (Allemagne) : saisie et orthographe"),
                (ReportStatus.Changed, "Langue du système"), (ReportStatus.Changed, "Programmes non Unicode"),
                (ReportStatus.Changed, "Langue de l'écran d'accueil et des nouveaux comptes"), (ReportStatus.Removed, "es-ES"),
            ],
            InstalledSandbox.ReportOf(run).Select(r => (r.Status, r.Name)));
        Assert.True(File.Exists(marker));
        var calls = pc.Calls;
        Assert.Contains("ajoute le paquet de-de", calls, StringComparison.Ordinal);
        Assert.Contains("/LimitAccess", calls, StringComparison.Ordinal);
        Assert.Contains("langues du compte de-DE, fr-FR, en-US", calls, StringComparison.Ordinal);
        Assert.Contains("pays 84", calls, StringComparison.Ordinal);
        Assert.Contains("tâche -Action System -Section languages -Output \"", calls, StringComparison.Ordinal);
        Assert.Contains("supprime la tâche SYSTEM", calls, StringComparison.Ordinal);
        Assert.Equal(name.EndsWith(".iso", StringComparison.Ordinal), calls.Contains("démonte langues.iso", StringComparison.Ordinal));
        Assert.Empty(Directory.GetDirectories(pc.PathOf(), "System-*", SearchOption.AllDirectories));
        Assert.Contains(Welcome + "\tLocaleName\ts\tde-DE", pc.Registry);
        Assert.Contains(@"HKU\S-1-5-21-1-2-3-1001\Control Panel\International" + "\tLocaleName\ts\tfr-FR", pc.Registry);
        Assert.Empty(Lines(pc.Compare(preset)));

        File.Delete(marker);
        var again = pc.Run(preset, "Apply", $"-Section languages -Report -Marker '{marker}'");
        Assert.Empty(InstalledSandbox.ReportOf(again));
        Assert.False(File.Exists(marker));
    }

    [UnixPowerShellFact]
    public void WithoutASource_WindowsUpdateGivesTheLanguage_AndNoMarkerIsWritten()
    {
        using var pc = French();
        pc.Add("update", "de-DE");
        var marker = pc.PathOf("ajouts");

        var run = pc.Run(German(), "Apply", $"-Section languages -Report -Marker '{marker}'");

        Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
        Assert.Contains("Install-Language de-DE sans composants", pc.Calls, StringComparison.Ordinal);
        Assert.DoesNotContain("/LimitAccess", pc.Calls, StringComparison.Ordinal);
        Assert.False(File.Exists(marker));
        Assert.True(pc.Compare(German()).IsCompliant);
    }

    [UnixPowerShellFact]
    public void ALanguageThatNoAllowedSourceHas_IsRefused_AndTheDefaultStays()
    {
        using var pc = French();
        pc.Add("update", "de-DE");
        var preset = German(pc.CreateSource("langues", LanguageFiles.Pack("it-IT")));
        preset.Languages.Remove = ["fr-FR"];

        var run = pc.Run(preset, "Apply", "-Section languages -Report");

        Assert.Equal(["Allemand (Allemagne) (de-DE)", "Langue par défaut"], InstalledSandbox.ReportOf(run).Where(r => r.Status == ReportStatus.Refused).Select(r => r.Name));
        Assert.DoesNotContain("Install-Language", pc.Calls, StringComparison.Ordinal);

        // La langue en usage n'est pas retirée tant que la nouvelle n'est pas réglée.
        Assert.Contains(pc.Registry, l => l.Contains("~fr-FR~", StringComparison.Ordinal) && l.EndsWith("\t112", StringComparison.Ordinal));
        Assert.Contains("ESSAI\tInterface\ts\tfr-FR", pc.Registry);

        preset.Features.LimitAccess = false;
        Assert.DoesNotContain(InstalledSandbox.ReportOf(pc.Run(preset, "Apply", "-Section languages -Report")), r => r.Status == ReportStatus.Refused);
        Assert.Contains("Install-Language de-DE", pc.Calls, StringComparison.Ordinal);
        Assert.True(pc.Compare(preset).IsCompliant);
    }

    [UnixPowerShellFact]
    public void AWildcard_KeepsTheLanguageOfTheSystem_AndRemovesTheFeaturesInReverseOrder()
    {
        using var pc = French("es-ES", "it-IT");
        var preset = new Preset { Name = "Poste" };
        preset.Languages.Remove = ["*", "!it-IT"];

        Assert.Equal(["es-ES|Present||"], Lines(pc.Compare(preset)));
        Assert.Equal(["es-ES"], InstalledSandbox.ReportOf(pc.Run(preset, "Apply", "-Section languages -Report")).Select(r => r.Name));
        Assert.True(pc.Compare(preset).IsCompliant);

        preset.Languages.Remove = ["fr-FR"];
        var removed = InstalledSandbox.ReportOf(pc.Run(preset, "Apply", "-Section languages -Report")).Select(r => r.Name).ToList();
        Assert.Equal(["Speech", "TextToSpeech", "Handwriting", "OCR", "Basic"], removed.SkipLast(1).Select(n => n.Split('.', '~')[1]));
        Assert.Equal("fr-FR", removed[^1]);
    }

    [UnixPowerShellFact]
    public void TheTaskThatRemovesAgain_RemovesALanguage_AndAddsNothing()
    {
        using var pc = French("es-ES");
        pc.Add("update", "de-DE");
        var preset = German();
        preset.Languages.Remove = ["es-ES"];
        preset.Components.RemoveAgain = true;
        Assert.True(InstalledScript.RemovesAgain(preset));

        var run = pc.Run(preset, "Again");

        Assert.Contains("Retiré : es-ES", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Install-Language", pc.Calls, StringComparison.Ordinal);
        Assert.Contains("ESSAI\tInterface\ts\tfr-FR", pc.Registry);
        preset.Languages.Remove = [];
        Assert.False(InstalledScript.RemovesAgain(preset));
    }

    [UnixPowerShellFact]
    public void ExistingAccounts_ChangeAtTheirNextSession_OnlyOnRequest()
    {
        using var pc = French("de-DE");
        var preset = German();
        preset.Languages.Features = [];

        var run = pc.Run(preset, "Apply", "-Section languages -Users -Report");

        Assert.Contains(InstalledSandbox.ReportOf(run), r => r.Name == "Langue de alice" && r.Detail == "de-DE, à sa prochaine session");
        Assert.Contains(pc.Registry, l => l.StartsWith(@"HKU\S-1-5-21-1-2-3-1001\Software\Microsoft\Windows\CurrentVersion\RunOnce" + "\tNTLikeLanguage\tx\t", StringComparison.Ordinal));
        var script = File.ReadAllText(Path.Combine(pc.Mount, "Windows", "Setup", "NTLike", "Language.ps1"));
        Assert.Contains("$ntlLocale = 'de-DE'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("@", script.Replace("@(", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(script);

        var after = pc.Compare(preset, "-Users");
        Assert.True(after.IsCompliant);
        Assert.Equal(["Langue de alice : à sa prochaine session."], after.Notes);
    }

    [UnixPowerShellFact]
    public void WithoutTheCommandsOfWindows11_IntlCplSetsTheAccounts_AndTheSystemLanguageIsNamed()
    {
        using var pc = French("de-DE");
        pc.State["without"] = new JsonArray("Copy-UserInternationalSettingsToSystem", "Set-SystemPreferredUILanguage");
        var preset = German();
        preset.Languages.Features = [];
        preset.Languages.Fallback = "en-US";

        var run = pc.Run(preset, "Apply", "-Section languages -Report");

        Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
        Assert.Contains("intl.cpl de-DE en-US 0407:00000407", pc.Calls, StringComparison.Ordinal);
        Assert.Contains("Langue du système : fr-FR, cette version de Windows n'a pas de commande pour elle.", run.Output, StringComparison.Ordinal);
        Assert.Contains("ESSAI\tInterface\ts\tfr-FR", pc.Registry);
        Assert.True(pc.Compare(preset).IsCompliant);
    }

    [UnixPowerShellFact]
    public void AsSystem_NoTaskIsNeeded_AndATaskThatFails_SaysSo()
    {
        using var pc = French("de-DE");
        var preset = German();
        preset.Languages.Features = [];
        pc.State["taskFails"] = true;

        var run = pc.Run(preset, "Apply", "-Section languages -Report");
        var refused = Assert.Single(InstalledSandbox.ReportOf(run), r => r.Status == ReportStatus.Refused);
        Assert.Equal(("Langue de l'écran d'accueil et des nouveaux comptes", "la tâche SYSTEM s'est arrêtée (code 267011)"), (refused.Name, refused.Detail));
        Assert.Contains("supprime la tâche SYSTEM", pc.Calls, StringComparison.Ordinal);

        pc.State["isSystem"] = true;
        Assert.Single(InstalledSandbox.ReportOf(pc.Run(preset, "Apply", "-Section languages -Report")));
        Assert.Single(TaskLine().Matches(pc.Calls));
        Assert.True(pc.Compare(preset).IsCompliant);
    }

    [UnixPowerShellFact]
    public void AnInterfaceLanguage_IsAnApplication_AboveItsBase()
    {
        using var pc = French("en-GB");
        pc.Windows = pc.Windows with { Languages = ["fr-FR", "en-GB"] };
        var folder = @"LocalExperiencePack\cy-gb\";
        var preset = new Preset { Name = "Poste" };
        preset.Languages.Add = ["cy-GB"];
        preset.Languages.Features = [];
        preset.Languages.Default = "cy-GB";
        preset.Languages.Sources = [pc.CreateSource("langues", folder + "LanguageExperiencePack.cy-GB.Neutral.appx", folder + "License.xml")];

        var run = pc.Run(preset, "Apply", "-Section languages -Report");

        Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
        Assert.Contains("ajoute l'application cy-GB avec sa licence", pc.Calls, StringComparison.Ordinal);
        Assert.Contains("langue du système en-GB", pc.Calls, StringComparison.Ordinal);
        Assert.Contains(Welcome + "\tLocaleName\ts\tcy-GB", pc.Registry);
        Assert.True(pc.Compare(preset).IsCompliant, string.Join('\n', Lines(pc.Compare(preset))));
    }

    [UnixPowerShellFact]
    public void UnusedLanguagesAreKept_ByTheirPoliciesAndTasks()
    {
        using var pc = French();
        pc.Add("tasks", new JsonObject { ["Path"] = @"\Microsoft\Windows\MUI\LPRemove", ["Enabled"] = true });
        pc.Add("tasks", new JsonObject { ["Path"] = @"\Microsoft\Windows\Autre", ["Enabled"] = true });
        var preset = new Preset { Name = "Poste" };
        preset.Languages.KeepUnused = true;
        preset.Components.RemoveAgain = true;

        Assert.Equal([@"\Microsoft\Windows\MUI\LPRemove", "Langues inutilisées conservées"], pc.Compare(preset).Differences.Select(d => d.Name));
        Assert.Equal(0, pc.Run(preset, "Apply").ExitCode);
        Assert.True(pc.Compare(preset).IsCompliant);
        Assert.False(InstalledScript.RemovesAgain(preset));
    }

    /// <summary>Le fichier de réponses choisit la langue des comptes : le rapport d'un poste issu de l'image ne la dit pas fausse.</summary>
    [Fact]
    public void AnImageWithItsOwnRegionalSettings_DoesNotCompareTheDefaultLanguage()
    {
        var preset = German();
        preset.Unattend.Enabled = false;
        Assert.Contains("\"default\":{\"interface\":\"de-DE\"", InstalledScript.ForImage(preset), StringComparison.Ordinal);

        preset.Unattend.Enabled = true;
        preset.Languages.Remove = ["*"];
        preset.Languages.Fallback = "en-US";
        var script = InstalledScript.ForImage(preset);
        Assert.DoesNotContain("\"default\":{\"interface\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("\"fallback\"", script, StringComparison.Ordinal);
        Assert.Contains("\"keep\":[\"de-DE\",\"en-US\"", script, StringComparison.Ordinal);
        Assert.Equal("de-DE", preset.Languages.Default);

        preset.Languages.Layout = LanguageLayout.ImagePerLanguage;
        Assert.DoesNotContain("\"languages\":{", InstalledScript.ForImage(preset), StringComparison.Ordinal);
    }

    /// <summary>Déclaration de la fonction de Windows : le compilateur de .NET la vérifie ici, sans l'appeler.</summary>
    [UnixPowerShellFact]
    public void TheNativeDeclaration_Compiles()
    {
        using var ps = new PowerShellHarness();
        var source = InstalledScript.Template("Languages").ReplaceLineEndings("\n");
        var start = source.IndexOf("@'\n", StringComparison.Ordinal);
        var end = source.IndexOf("\n'@", start, StringComparison.Ordinal);
        var run = ps.RunScript($"Add-Type -Namespace 'Ntlike.Installed' -Name 'Languages' -MemberDefinition {source[start..end]}\n'@\n[Ntlike.Installed.Languages].GetMethod('System').ReturnType.FullName");
        Assert.True(run.Output.Trim() == "System.String", run.Output + run.Error);
    }

    [GeneratedRegex("^tâche -Action System", RegexOptions.Multiline)]
    private static partial Regex TaskLine();
}
