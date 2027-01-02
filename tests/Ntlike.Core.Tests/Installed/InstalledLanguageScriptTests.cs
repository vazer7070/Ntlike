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

    private const string Alice = @"HKU\S-1-5-21-1-2-3-1001\Control Panel\Desktop";

    private const string Spanish = "Espagnol (Espagne) (es-ES)";

    private const string StillShown = "Français (France) (fr-FR) reste : c'est encore la langue du système.";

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
                Spanish + "|Present||",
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
        var source = pc.CreateSource(name, @"LanguagesAndOptionalFeatures\" + LanguageFiles.Pack("de-DE"), @"LanguagesAndOptionalFeatures\" + LanguageFiles.Feature("Basic", "de-DE"));
        var preset = German(source);
        preset.Languages.Remove = ["es-*"];
        var marker = pc.PathOf("ajouts");

        var run = pc.Run(preset, "Apply", $"-Section languages -Report -Marker '{marker}'");

        Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
        Assert.Equal(
            [
                (ReportStatus.Added, "Allemand (Allemagne) (de-DE)"), (ReportStatus.Added, "Allemand (Allemagne) : saisie et orthographe"),
                (ReportStatus.Changed, "Langue du système"), (ReportStatus.Changed, "Programmes non Unicode"),
                (ReportStatus.Changed, "Langue de l'écran d'accueil et des nouveaux comptes"), (ReportStatus.Removed, Spanish),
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

    /// <summary>Windows éteint : DISM ajoute et retire les langues, sans commande du Windows démarré ; la langue par défaut reste à régler.</summary>
    [UnixPowerShellFact]
    public void ASwitchedOffWindows_ReceivesItsLanguages_ButNotItsDefault()
    {
        using var pc = French("es-ES", "en-GB");
        pc.Windows = pc.Windows with { Languages = ["fr-FR", "es-ES", "en-GB"] };
        pc.SwitchOff();
        const string welsh = @"LocalExperiencePack\cy-gb\";
        var preset = German(
            pc.CreateSource("langues", LanguageFiles.Pack("de-DE"), LanguageFiles.Feature("Basic", "de-DE")),
            pc.CreateSource("modules", welsh + "LanguageExperiencePack.cy-GB.Neutral.appx", welsh + "License.xml"));
        preset.Languages.Add.Add("cy-GB");
        preset.Languages.Remove = ["es-*"];

        var run = pc.Run(preset, "Apply", "-Report");

        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Equal(
            [
                (ReportStatus.Added, "Allemand (Allemagne) (de-DE)"), (ReportStatus.Added, "Gallois (Royaume-Uni) (cy-GB)"),
                (ReportStatus.Added, "Allemand (Allemagne) : saisie et orthographe"), (ReportStatus.Removed, Spanish),
            ],
            InstalledSandbox.ReportOf(run).Select(r => (r.Status, r.Name)));
        Assert.Contains("ajoute le paquet de-de", pc.Calls, StringComparison.Ordinal);
        Assert.Contains("ajoute l'application cy-GB avec sa licence", pc.Calls, StringComparison.Ordinal);
        Assert.Contains("Non fait par ce script : Langue par défaut.", run.Output, StringComparison.Ordinal);
        Assert.Equal(["Langue du système|Different|de-DE|fr-FR"], Lines(pc.Compare(preset)));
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
    public void AWildcard_KeepsTheLanguageOfTheSystem_AndTheFeaturesFollowTheirLanguageInReverseOrder()
    {
        using var pc = French("es-ES", "it-IT");
        var preset = new Preset { Name = "Poste" };
        preset.Languages.Remove = ["*", "!it-IT"];

        Assert.Equal([Spanish + "|Present||"], Lines(pc.Compare(preset)));
        Assert.Equal([Spanish], InstalledSandbox.ReportOf(pc.Run(preset, "Apply", "-Section languages -Report")).Select(r => r.Name));
        Assert.True(pc.Compare(preset).IsCompliant);

        preset.Languages.Remove = ["fr-FR"];
        var removed = InstalledSandbox.ReportOf(pc.Run(preset, "Apply", "-Section languages -Report")).Select(r => r.Name).ToList();
        Assert.Equal("Français (France) (fr-FR)", removed[0]);
        Assert.Equal(["Speech", "TextToSpeech", "Handwriting", "OCR", "Basic"], removed.Skip(1).Select(n => n.Split('.', '~')[1]));
    }

    /// <summary>
    /// Le module d'abord : si Windows le garde, rien d'autre de la langue ne part, et les autres langues partent. Sinon ses composants et les
    /// textes des fonctionnalités suivent ; un texte masqué part avec son paquet.
    /// </summary>
    [UnixPowerShellTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARemovedLanguage_LeavesWhole_OrNotAtAll(bool isRefused)
    {
        const string pack = "Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.1";
        const string notepad = "Microsoft-Windows-Notepad-System-FoD-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.6584";
        const string hidden = "Microsoft-Windows-Notepad-System-FoD-merged-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.6584";
        using var pc = French("es-ES", "it-IT");
        foreach (var (name, visibility) in new[] { (notepad, 1), (hidden, 2), (notepad.Replace("fr-FR", "it-IT", StringComparison.Ordinal), 1), (notepad.Replace("fr-FR", string.Empty, StringComparison.Ordinal), 1) })
        {
            pc.Number(Packages + name, "CurrentState", 112);
            pc.Number(Packages + name, "Visibility", visibility);
        }

        if (isRefused)
        {
            pc.State["refused"] = new JsonArray(pack);
        }

        var preset = new Preset { Name = "Poste" };
        preset.Languages.Remove = ["fr-FR", "es-ES"];

        var run = pc.Run(preset, "Apply", "-Section languages -Report");

        var report = InstalledSandbox.ReportOf(run);
        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Equal(
            isRefused ? [Spanish] : [Spanish, "Français (France) (fr-FR)", .. new[] { "Speech", "TextToSpeech", "Handwriting", "OCR", "Basic" }.Select(k => $"Language.{k}~~~fr-FR~0.0.1.0"), notepad],
            report.Where(r => r.Status == ReportStatus.Removed).Select(r => r.Name));
        Assert.Equal(
            isRefused ? [("Français (France) (fr-FR)", "rien n'a été retiré : refusé par Windows (0x800F0825)")] : [],
            report.Where(r => r.Status == ReportStatus.Refused).Select(r => (r.Name, r.Detail)));
        Assert.Equal(isRefused ? ["Français (France) (fr-FR)|Present||"] : [], Lines(pc.Compare(preset)));
    }

    /// <summary>
    /// Sans module, l'application est l'interface de la langue : si Windows la garde, provisionnée ou installée pour un compte, ses composants
    /// restent.
    /// </summary>
    [UnixPowerShellTheory]
    [InlineData("rien")]
    [InlineData("provisionnée")]
    [InlineData("installée")]
    public void AnInterfaceThatIsAnApplication_LeavesWhole_OrNotAtAll(string refused)
    {
        const string provisioned = "Microsoft.LanguageExperiencePackcy-GB_1.0_neutral__8wekyb3d8bbwe";
        const string installed = "Microsoft.LanguageExperiencePackcy-GB_2.0_neutral__8wekyb3d8bbwe";
        const string welsh = "Gallois (Royaume-Uni) (cy-GB)";
        const string reason = "refusé par Windows (0x80073CFA)";
        using var pc = French("en-GB");
        pc.Add("provisioned", provisioned);
        pc.Add("installed", new JsonObject { ["name"] = installed, ["kind"] = "Store", ["folder"] = string.Empty });
        string[] features = [.. new[] { "OCR", "Basic" }.Select(k => $"Language.{k}~~~cy-GB~0.0.1.0")];
        foreach (var feature in features)
        {
            pc.Add("capabilities", new JsonObject { ["Name"] = feature, ["State"] = "Installed" });
        }

        pc.State["refused"] = refused switch { "provisionnée" => new JsonArray(provisioned), "installée" => new JsonArray(installed), _ => new JsonArray() };
        var preset = new Preset { Name = "Poste" };
        preset.Languages.Remove = ["cy-GB"];

        var run = pc.Run(preset, "Apply", "-Section languages -Report");

        var report = InstalledSandbox.ReportOf(run);
        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Equal(
            refused switch { "provisionnée" => [], "installée" => [(welsh, provisioned)], _ => [(welsh, provisioned), (welsh, installed), .. features.Select(f => (f, (string?)null))] },
            report.Where(r => r.Status == ReportStatus.Removed).Select(r => (r.Name, r.Detail)));
        Assert.Equal(
            refused switch { "provisionnée" => [(welsh, "rien n'a été retiré : " + reason)], "installée" => [(welsh, reason)], _ => [] },
            report.Where(r => r.Status == ReportStatus.Refused).Select(r => (r.Name, r.Detail)));
        Assert.Equal(refused == "rien" ? [] : [welsh + "|Present||"], Lines(pc.Compare(preset)));
    }

    /// <summary>Un composant parti avec le module n'est pas un refus.</summary>
    [UnixPowerShellFact]
    public void FeaturesThatLeaveWithTheirLanguage_AreNotRefused()
    {
        using var pc = French("es-ES", "it-IT");
        pc.State["together"] = true;
        var preset = new Preset { Name = "Poste" };
        preset.Languages.Remove = ["fr-FR"];

        var run = pc.Run(preset, "Apply", "-Section languages -Report");

        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.DoesNotContain(InstalledSandbox.ReportOf(run), r => r.Status == ReportStatus.Refused);
        Assert.True(pc.Compare(preset).IsCompliant);
    }

    /// <summary>Des textes restés après un retrait plus ancien sont une différence, et une correction les retire.</summary>
    [UnixPowerShellFact]
    public void TextsLeftByALanguage_AreRemovedToo()
    {
        const string text = "Microsoft-Windows-Notepad-System-FoD-Package~31bf3856ad364e35~amd64~es-ES~10.0.26100.6584";
        using var pc = French();
        pc.Number(Packages + text, "CurrentState", 112);
        pc.Number(Packages + text, "Visibility", 1);
        var preset = new Preset { Name = "Poste" };
        preset.Languages.Remove = ["es-ES"];

        Assert.Equal([Spanish + " : composants de langue|Present||"], Lines(pc.Compare(preset)));
        Assert.Equal([text], InstalledSandbox.ReportOf(pc.Run(preset, "Apply", "-Section languages -Report")).Select(r => r.Name));
        Assert.True(pc.Compare(preset).IsCompliant);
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

        Assert.Contains("Retiré : " + Spanish, run.Output, StringComparison.Ordinal);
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
    public void AChangeStillWaiting_DoesNotTakeAnAccountOutOfTheLanguageAskedSince()
    {
        using var pc = French("de-DE");
        var german = German();
        german.Languages.Features = [];
        pc.Run(german, "Apply", "-Section languages -Users -Report");
        var french = new Preset { Name = "Poste" };
        french.Languages.Default = "fr-FR";

        var found = pc.Compare(french, "-Users");
        Assert.Contains("Langue de alice|Different|fr-FR|autre langue à sa prochaine session", Lines(found));
        var run = pc.Run(french, "Apply", "-Section languages -Users -Report");

        Assert.Contains(InstalledSandbox.ReportOf(run), r => r.Name == "Langue de alice" && r.Detail == "fr-FR, déjà en place");
        Assert.DoesNotContain(pc.Registry, l => l.Contains("NTLikeLanguage", StringComparison.Ordinal));
        Assert.True(pc.Compare(french, "-Users").IsCompliant);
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

    /// <summary>
    /// La langue du système reste tant que celle qui la remplace n'est pas réglée : sans commande de Windows, puis dans la tâche qui refait les
    /// retraits.
    /// </summary>
    [UnixPowerShellFact]
    public void TheLanguageOfTheSystem_StaysUntilItsReplacementIsSet()
    {
        using (var pc = French("de-DE"))
        {
            pc.State["without"] = new JsonArray("Set-SystemPreferredUILanguage");
            var preset = German();
            preset.Languages.Features = [];
            preset.Languages.Remove = ["fr-FR"];

            var run = pc.Run(preset, "Apply", "-Section languages -Report");

            Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
            Assert.DoesNotContain(InstalledSandbox.ReportOf(run), r => r.Status == ReportStatus.Removed);
            Assert.Single(run.Output.Split('\n'), l => l.Contains(StillShown, StringComparison.Ordinal));
            var after = pc.Compare(preset);
            Assert.True(after.IsCompliant, string.Join('\n', Lines(after)));
            Assert.Contains(StillShown, after.Notes);
        }

        using (var pc = French())
        {
            var preset = German(pc.CreateSource("langues", LanguageFiles.Pack("it-IT")));
            preset.Languages.Remove = ["fr-FR"];
            preset.Components.RemoveAgain = true;
            Assert.Contains("Français (France) (fr-FR)|Present||", Lines(pc.Compare(preset)));
            Assert.Equal(7, pc.Run(preset, "Apply").ExitCode);

            Directory.CreateDirectory(pc.PathOf("tache"));
            var again = pc.Run(preset, "Again");

            Assert.True(again.ExitCode == 0, again.Output + again.Error);
            Assert.Contains(StillShown, again.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("Langue par défaut", again.Output, StringComparison.Ordinal);
            Assert.Contains(pc.Registry, l => l.Contains("~fr-FR~", StringComparison.Ordinal) && l.EndsWith("\t112", StringComparison.Ordinal));

            // La nouvelle langue est réglée depuis : la tâche retire l'ancienne.
            pc.Text("ESSAI", "Interface", "de-DE");
            Assert.Contains("Retiré : Français (France) (fr-FR)", pc.Run(preset, "Again").Output, StringComparison.Ordinal);
        }
    }

    /// <summary>Un motif épargne la langue qu'un compte existant affiche ; nommée, elle part, et le compte est nommé.</summary>
    [UnixPowerShellTheory]
    [InlineData("PreferredUILanguages")]
    [InlineData("PreferredUILanguagesPending")]
    public void TheDisplayLanguageOfAnAccount_IsSparedByAPattern_AndNamedOtherwise(string value)
    {
        using var pc = French("es-ES", "it-IT");
        pc.List(Alice, value, "es-ES", "fr-FR");
        var preset = new Preset { Name = "Poste" };
        preset.Languages.Remove = ["*"];

        Assert.Equal(["Italien (Italie) (it-IT)|Present||"], Lines(pc.Compare(preset)));
        Assert.Equal(["Italien (Italie) (it-IT)"], InstalledSandbox.ReportOf(pc.Run(preset, "Apply", "-Section languages -Report")).Select(r => r.Name));

        preset.Languages.Remove = ["es-ES"];
        const string told = Spanish + " est la langue d'affichage de alice, qui prendra celle du système.";
        Assert.Contains(told, pc.Compare(preset).Notes);
        var run = pc.Run(preset, "Apply", "-Section languages -Report");
        Assert.Contains(told, run.Output, StringComparison.Ordinal);
        Assert.Equal([Spanish], InstalledSandbox.ReportOf(run).Select(r => r.Name));
    }

    [UnixPowerShellFact]
    public void AComponentThatThisWindowsDoesNotKnow_IsNamed()
    {
        using var pc = French("de-DE");
        var preset = new Preset { Name = "Poste" };
        preset.Languages.Add = ["de-DE", "it-IT"];
        preset.Languages.Features = [LanguageFeature.Handwriting, LanguageFeature.Basic];
        foreach (var item in pc.State["capabilities"]!.AsArray().Where(c => c!["Name"]!.GetValue<string>().Contains("de-DE", StringComparison.Ordinal)))
        {
            item!["State"] = "Installed";
        }

        pc.Number($"{Packages}Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~it-IT~10.0.26100.1", "CurrentState", 112);
        const string unknown = "Inconnu de cette version de Windows : Italien (Italie) : saisie et orthographe, Italien (Italie) : écriture manuscrite.";

        var found = pc.Compare(preset);
        Assert.True(found.IsCompliant, string.Join('\n', Lines(found)));
        Assert.Equal([unknown], found.Notes);
        var run = pc.Run(preset, "Apply", "-Section languages");
        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Contains(unknown, run.Output, StringComparison.Ordinal);
    }

    /// <summary>Une source introuvable ne donne pas le droit de prendre Windows Update : le preset réserve ses ajouts à ses sources.</summary>
    [UnixPowerShellTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASourceThatIsMissing_IsNotReplacedByWindowsUpdate(bool limited)
    {
        using var pc = French();
        pc.Add("update", "de-DE");
        pc.Add("capabilities", new JsonObject { ["Name"] = "OpenSSH.Server~~~~0.0.1.0", ["State"] = "NotPresent" });
        var preset = German(pc.PathOf("absente.iso"));
        preset.Features.LimitAccess = limited;
        preset.Features.AddCapabilities = ["OpenSSH.Server*"];

        var run = pc.Run(preset, "Apply", "-Section 'languages,capabilities' -Report", new Ntlike.Core.Planning.PhysicalPlanInputs());

        Assert.Equal(!limited, pc.Calls.Contains("Install-Language de-DE", StringComparison.Ordinal));
        Assert.Equal(limited ? 2 : 0, Regex.Matches(pc.Calls, "/LimitAccess").Count);
        Assert.Equal(limited, InstalledSandbox.ReportOf(run).Any(r => r is { Status: ReportStatus.Refused, Detail: "module linguistique absent des sources" }));
        Assert.Contains("source introuvable", run.Output + run.Error, StringComparison.Ordinal);
    }

    /// <summary>Une région n'a pas d'interface : formats, clavier et programmes non Unicode changent, la langue du système reste.</summary>
    [UnixPowerShellFact]
    public void ARegionByDefault_ChangesTheFormats_AndTheComputerIsThenCompliant()
    {
        using var pc = French();
        pc.List(Alice, "PreferredUILanguages", "fr-FR");
        var preset = new Preset { Name = "Poste" };
        preset.Languages.Default = "fr-BE";
        Assert.DoesNotContain("\"interface\":\"fr-BE\"", InstalledScript.Generate(preset), StringComparison.Ordinal);

        var run = pc.Run(preset, "Apply", "-Section languages -Users -Report");

        Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
        Assert.DoesNotContain(InstalledSandbox.ReportOf(run), r => r.Status == ReportStatus.Refused);
        Assert.Contains(Welcome + "\tLocaleName\ts\tfr-BE", pc.Registry);
        Assert.Contains("ESSAI\tInterface\ts\tfr-FR", pc.Registry);
        Assert.Contains("non Unicode fr-BE", pc.Calls, StringComparison.Ordinal);
        Assert.DoesNotContain(pc.Registry, l => l.StartsWith(@"HKU\.DEFAULT\Control Panel\Desktop" + "\t", StringComparison.Ordinal));
        var after = pc.Compare(preset, "-Users");
        Assert.True(after.IsCompliant, string.Join('\n', Lines(after)));

        // Sans les commandes de Windows 11, le fichier d'intl.cpl n'a pas non plus d'interface.
        using var old = French();
        old.State["without"] = new JsonArray("Copy-UserInternationalSettingsToSystem", "Set-SystemPreferredUILanguage");
        run = old.Run(preset, "Apply", "-Section languages -Report");
        Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
        Assert.Contains("intl.cpl   080c:", old.Calls, StringComparison.OrdinalIgnoreCase);
        Assert.True(old.Compare(preset).IsCompliant);
    }

    /// <summary>« Une image par langue » ne vaut que pour l'image : le script d'un poste compare et ajoute toutes les langues du preset.</summary>
    [UnixPowerShellFact]
    public void OneLanguagePerImage_IsStillComparedOnAComputer()
    {
        using var pc = French();
        var preset = German();
        preset.Languages.Layout = LanguageLayout.ImagePerLanguage;
        preset.Languages.Remove = ["es-*"];
        preset.Components.RemoveAgain = true;

        Assert.Contains("\"languages\":{", InstalledScript.Generate(preset), StringComparison.Ordinal);
        Assert.DoesNotContain("\"languages\":{", InstalledScript.ForImage(preset), StringComparison.Ordinal);
        Assert.False(InstalledScript.ImageRemovesAgain(preset));
        Assert.Contains("Allemand (Allemagne) (de-DE)|Missing||", Lines(pc.Compare(preset)));
    }

    /// <summary>NTLike arrêté pendant un travail de SYSTEM : le suivant retire sa tâche et son dossier, sauf s'ils servent encore.</summary>
    [UnixPowerShellTheory]
    [InlineData("Ready")]
    [InlineData("Running")]
    public void WhatAStoppedChangeLeft_IsRemovedBeforeTheNext(string state)
    {
        var left = "NTLike-" + new string('a', 32);
        using var pc = French("de-DE");
        pc.State["leftTasks"] = new JsonArray(
            new JsonObject { ["TaskName"] = left, ["State"] = state },
            new JsonObject { ["TaskName"] = "NTLike-Rapport", ["State"] = "Ready" });
        var folder = Directory.CreateDirectory(pc.PathOf("System-" + new string('b', 32))).FullName;
        File.WriteAllText(Path.Combine(folder, "secret.txt"), "x");
        var preset = German();
        preset.Languages.Features = [];

        var run = pc.Run(preset, "Apply", "-Section languages");

        Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
        Assert.Contains("tâche -Action System", pc.Calls, StringComparison.Ordinal);
        Assert.Equal(state == "Ready", pc.Calls.Contains("supprime le reste " + left, StringComparison.Ordinal));
        Assert.DoesNotContain("NTLike-Rapport", pc.Calls, StringComparison.Ordinal);
        Assert.Equal(state == "Running", Directory.Exists(folder));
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
