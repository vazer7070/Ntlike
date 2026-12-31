using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Media.Usb;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Languages;

/// <summary>Scripts de langue, vraiment exécutés avec un DISM simulé qui garde l'état d'une image.</summary>
public sealed class LanguageScriptTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ntlike-langues-").FullName;

    public LanguageScriptTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "etat"));
        Directory.CreateDirectory(Path.Combine(_root, "image"));
        Directory.CreateDirectory(Path.Combine(_root, "media", "sources"));
    }

    private string Source => Path.Combine(_root, "source");

    private string[] Calls => File.Exists(State("appels")) ? [.. File.ReadAllLines(State("appels")).Select(l => l.Replace(_root, string.Empty, StringComparison.Ordinal))] : [];

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string State(string name) => Path.Combine(_root, "etat", name);

    private void AddSource(params string[] files)
    {
        foreach (var file in files)
        {
            var path = Path.Combine([Source, .. file.Split('\\')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
        }
    }

    /// <summary>
    /// DISM simulé : /Get-… lit l'état, /Add-… et /Remove-… l'écrivent ; ce qui contient « refus », ou une ligne de ce fichier, échoue. Les
    /// paquets de « attente » restent à finir : tant qu'il y en a, ou que pending.xml existe, aucun module ne part, sauf si « accepte » existe.
    /// Avec « ensemble », les composants et les autres paquets « LanguagePack » partent avec le module, et DISM ne les connaît plus. Une ligne de
    /// « sans » est une lecture que DISM refuse à ce Windows.
    /// </summary>
    private string Dism()
    {
        var path = Path.Combine(_root, "dism.sh");
        File.WriteAllText(path, $$"""
            #!/bin/sh
            S='{{Path.Combine(_root, "etat")}}'
            has() { [ -f "$S/$1" ] && grep -qiF -- "$2" "$S/$1"; }
            list() { [ -f "$S/$1" ] && while read -r l; do echo "$2 : $l"; if has attente "$l"; then echo 'State : Install Pending'; else echo 'State : Installed'; fi; echo; done < "$S/$1"; }
            [ -f "$S/sans" ] && while read -r r || [ -n "$r" ]; do case "$*" in *"$r"*) exit 50;; esac; done < "$S/sans"
            case "$*" in
              *Get-Packages*) list paquets 'Package Identity'; exit 0;;
              *Get-Capabilities*) list capacites 'Capability Identity'; echo 'Capability Identity : App.Absente~~~~0.0.1.0'; echo 'State : Not Present'; exit 0;;
              *Get-Intl*) echo "Default system UI language : $(cat "$S/langue" 2>/dev/null || echo fr-FR)"; exit 0;;
              *Get-ProvisionedAppxPackages*) list applis 'PackageName'; exit 0;;
            esac
            shift
            verb="$1"; shift
            echo "$verb $1 $2" | sed 's# /LogPath.*##; s# /English.*##; s# *$##' >> "$S/appels"
            name="${1#*:}"
            [ -f "$S/refus" ] && while read -r r || [ -n "$r" ]; do case "$verb $name" in *"$r"*) exit 87;; esac; done < "$S/refus"
            case "$*" in *refus*) exit 87;; *manque*) exit 1;; esac
            case "$verb" in
              /Add-Capability) echo "$name" >> "$S/capacites";;
              /Add-Package) echo "$name" >> "$S/ajouts";;
              /Set-AllIntl:*) has paquets "~${verb#*:}~" || has ajouts "${verb#*:}" || exit 87; echo "${verb#*:}" > "$S/langue";;
              /Remove-Capability)
                has capacites "$name" || exit 87
                grep -vxF -- "$name" "$S/capacites" > "$S/reste"; mv "$S/reste" "$S/capacites";;
              /Remove-ProvisionedAppxPackage)
                has applis "$name" || exit 87
                grep -vxF -- "$name" "$S/applis" > "$S/reste"; mv "$S/reste" "$S/applis";;
              /Remove-Package)
                has paquets "$name" || exit 87
                case "$name" in *Client-LanguagePack-Package~*)
                  if [ ! -f "$S/accepte" ]; then
                    { [ -f "$S/attente" ] || [ -f '{{Path.Combine(_root, "image")}}/Windows/WinSxS/pending.xml' ]; } && exit 47
                    case "$name" in *"~$(cat "$S/langue" 2>/dev/null || echo fr-FR)~"*) exit 87;; esac
                  fi
                  if [ -f "$S/ensemble" ]; then
                    : > "$S/capacites"
                    grep -v "LanguagePack.*~$(echo "$name" | cut -d'~' -f4)~" "$S/paquets" > "$S/reste"; mv "$S/reste" "$S/paquets"
                  fi;;
                esac
                grep -vxF -- "$name" "$S/paquets" > "$S/reste"; mv "$S/reste" "$S/paquets";;
              /Gen-LangINI) { printf '[Available UI Languages]\r\n'; { cat "$S/ini" 2>/dev/null || echo 'fr-FR = 3'; } | sed 's/$/\r/'; printf '\r\n[Fallback Languages]\r\nfr-FR = en-us\r\n'; } > "${1#*:}/sources/lang.ini";;
            esac
            exit 0
            """.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    private PwshResult Run(ImageTargetKind kind, Func<PlanContext, IEnumerable<PlanStep>> steps, Action<Preset> edit, int build = 26200, WimImageInfo? info = null)
    {
        var preset = new Preset { Name = "Test" };
        preset.Languages.Sources = [@"D:\Langues"];
        edit(preset);
        var context = TestContexts.Create(preset, kind: kind, build: build, tools: new TestTools { DismPath = Dism() }, info: info);

        // Toutes les étapes, même après un échec, comme avec « poursuivre malgré les erreurs ».
        var results = steps(context).ToList().ConvertAll(s => PwshRunner.Run(((PowerShellAction)s.Actions[0]).Script
            .Replace(@"D:\Langues", Source, StringComparison.Ordinal)
            .Replace(context.Target!.MountDirectory, Path.Combine(_root, "image"), StringComparison.Ordinal)
            .Replace(context.Layout.MediaDirectory, Path.Combine(_root, "media"), StringComparison.Ordinal)));
        Assert.NotEmpty(results);
        return new PwshResult(results.Max(r => r.ExitCode), string.Join('\n', results.Select(r => r.Output)));
    }

    /// <summary>Lignes du rapport de construction : état, nom et détail.</summary>
    private static List<(string Status, string Name, string? Detail)> Report(PwshResult result) =>
    [
        .. result.Output.ReplaceLineEndings("\n").Split('\n').Where(l => l.StartsWith("##ntlike report ", StringComparison.Ordinal))
            .Select(l => System.Text.Json.Nodes.JsonNode.Parse(l["##ntlike report ".Length..])!)
            .Select(n => ((string)n["status"]!, (string)n["name"]!, (string?)n["detail"])),
    ];

    [UnixPowerShellFact]
    public void Install_AddsWhatTheSourcesHave_AndSaysTheRest()
    {
        AddSource([.. LanguageFiles.Media("de-DE").Where(f => !f.Contains("Speech", StringComparison.Ordinal))]);
        File.WriteAllLines(State("paquets"), ["Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.6584"]);

        var result = Run(ImageTargetKind.Install, LanguagePlanner.Add, p =>
        {
            p.Languages.Add = ["fr-FR", "de-DE"];
            p.Languages.Features = [LanguageFeature.Basic, LanguageFeature.Ocr, LanguageFeature.Speech];
            p.Languages.Default = "de-DE";
        });

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal(
            [
                "/Add-Package /PackagePath:/source/LanguagesAndOptionalFeatures/" + LanguageFiles.Pack("de-DE"),
                "/Set-AllIntl:de-DE",
                "/Add-Capability /CapabilityName:Language.Basic~~~de-DE~0.0.1.0 /Source:/source/LanguagesAndOptionalFeatures",
                "/Add-Capability /CapabilityName:Language.OCR~~~de-DE~0.0.1.0 /Source:/source/LanguagesAndOptionalFeatures",
            ],
            Calls);
        Assert.Contains("\"status\":\"added\",\"name\":\"Allemand (Allemagne) (de-DE)\"", result.Output, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"notFound\",\"name\":\"Allemand (Allemagne) : reconnaissance vocale\"", result.Output, StringComparison.Ordinal);
        Assert.Contains("Déjà dans l'image", result.Output.Replace("\\u0027", "'", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    /// <summary>Un composant que DISM refuse est au rapport et fait échouer son étape, que la construction dépasse ; les autres sont ajoutés.</summary>
    [UnixPowerShellFact]
    public void Install_AComponentThatDismRefuses_FailsItsOwnStep()
    {
        AddSource(LanguageFiles.Media("de-DE"));
        File.WriteAllText(State("refus"), "Language.OCR");

        var steps = new List<PlanStep>();
        var result = Run(ImageTargetKind.Install, c => steps = [.. LanguagePlanner.Add(c)], p =>
        {
            p.Languages.Add = ["de-DE"];
            p.Languages.Features = [LanguageFeature.Basic, LanguageFeature.Ocr, LanguageFeature.Speech];
            p.Languages.Default = "de-DE";
        });

        Assert.False(result.Succeeded);
        Assert.Equal([FailurePolicy.Abort, FailurePolicy.Continue], steps.ConvertAll(s => s.OnFailure));
        Assert.Contains("OCR", steps[1].Actions.OfType<PowerShellAction>().Single().Script, StringComparison.Ordinal);
        Assert.Contains("/Set-AllIntl:de-DE", Calls);
        Assert.Contains(("refused", "Allemand (Allemagne) : reconnaissance de caractères", "DISM : 87"), Report(result));
        Assert.Contains(Report(result), l => l is { Status: "added", Name: "Allemand (Allemagne) : reconnaissance vocale" });
    }

    [UnixPowerShellFact]
    public void Install_StopsWhenALanguageIsMissing_AfterTheOthers()
    {
        AddSource(LanguageFiles.Media("de-DE"));

        var result = Run(ImageTargetKind.Install, LanguagePlanner.Add, p =>
        {
            p.Languages.Add = ["es-ES", "de-DE"];
            p.Languages.Features = [];
        });

        Assert.False(result.Succeeded);
        Assert.Contains("Espagnol (Espagne) (es-ES) : module linguistique introuvable", result.Output.ReplaceLineEndings(" "), StringComparison.Ordinal);
        Assert.Single(Calls, c => c.Contains("de-de", StringComparison.Ordinal));
    }

    /// <summary>Langue par défaut refusée ou absente : celle de l'image reste, les autres retraits se font.</summary>
    [UnixPowerShellTheory]
    [InlineData("module")]
    [InlineData("réglage")]
    [InlineData("source")]
    [InlineData("rien")]
    public void Install_KeepsTheLanguageOfTheImage_WhenItsReplacementFails(string failure)
    {
        if (failure != "source")
        {
            AddSource(LanguageFiles.Media("de-DE"));
        }

        File.WriteAllText(State("refus"), failure switch { "module" => "Add-Package", "réglage" => "Set-AllIntl", _ => "aucun" });
        File.WriteAllLines(State("paquets"),
        [
            "Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.6584",
            "Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~es-ES~10.0.26100.6584",
        ]);

        var result = Run(ImageTargetKind.Install, LanguagePlanner.Add, p =>
        {
            p.Languages.Add = ["de-DE"];
            p.Languages.Features = [];
            p.Languages.Default = "de-DE";
            p.Languages.Remove = ["fr-FR", "es-ES"];
        });

        Assert.Equal(failure == "rien", result.Succeeded);
        Assert.Contains(Calls, c => c.StartsWith("/Remove-Package", StringComparison.Ordinal) && c.Contains("~es-ES~", StringComparison.Ordinal));
        Assert.Equal(failure == "rien", Calls.Any(c => c.StartsWith("/Remove-Package", StringComparison.Ordinal) && c.Contains("~fr-FR~", StringComparison.Ordinal)));
        Assert.Equal(failure != "rien", result.Output.Contains("\"status\":\"info\",\"name\":\"fr-FR\"", StringComparison.Ordinal));
    }

    /// <summary>Un motif garde la langue d'interface de l'image ; après le module, les composants partent dans l'ordre inverse de leur ajout.</summary>
    [UnixPowerShellFact]
    public void Remove_ByPattern_KeepsTheLanguageOfTheImage()
    {
        File.WriteAllLines(State("paquets"),
        [
            "Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.6584",
            "Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~de-DE~10.0.26100.6584",
            "Microsoft-Windows-LanguageFeatures-Basic-de-de-Package~31bf3856ad364e35~amd64~~10.0.26100.1",
        ]);
        File.WriteAllLines(State("capacites"), ["Language.Basic~~~de-DE~0.0.1.0", "Language.Basic~~~fr-FR~0.0.1.0", "Language.Speech~~~de-DE~0.0.1.0", "Language.Fonts.Jpan~~~und-JPAN~0.0.1.0", "Language.TextToSpeech~~~de-DE~0.0.1.0"]);
        File.WriteAllLines(State("applis"), ["Microsoft.LanguageExperiencePackca-ES_26100.1.1.0_neutral__8wekyb3d8bbwe", "Microsoft.Paint_1.0_neutral__8wekyb3d8bbwe"]);

        var result = Run(ImageTargetKind.Install, LanguagePlanner.BeforeUpdates, p => p.Languages.Remove = ["*"]);

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal(
            [
                "/Remove-Package /PackageName:Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~de-DE~10.0.26100.6584",
                "/Remove-ProvisionedAppxPackage /PackageName:Microsoft.LanguageExperiencePackca-ES_26100.1.1.0_neutral__8wekyb3d8bbwe",
                "/Remove-Capability /CapabilityName:Language.Speech~~~de-DE~0.0.1.0",
                "/Remove-Capability /CapabilityName:Language.TextToSpeech~~~de-DE~0.0.1.0",
                "/Remove-Capability /CapabilityName:Language.Basic~~~de-DE~0.0.1.0",
            ],
            Calls);
    }

    private const string Pack = "Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.6584";
    private const string Notepad = "Microsoft-Windows-Notepad-System-FoD-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.6584";
    private const string NotepadWow64 = "Microsoft-Windows-Notepad-System-FoD-Package~31bf3856ad364e35~wow64~fr-FR~10.0.26100.6584";

    /// <summary>Image en français qui a encore l'espagnol, avec les textes français d'une fonctionnalité.</summary>
    private void French()
    {
        File.WriteAllText(State("langue"), "es-ES");
        File.WriteAllLines(State("paquets"),
        [
            Pack, Pack.Replace("fr-FR", "es-ES", StringComparison.Ordinal), Notepad, NotepadWow64, Notepad.Replace("fr-FR", string.Empty, StringComparison.Ordinal),
            Notepad.Replace("fr-FR", "es-ES", StringComparison.Ordinal),
        ]);
        File.WriteAllLines(State("capacites"), ["Language.Basic~~~fr-FR~0.0.1.0", "Language.OCR~~~fr-FR~0.0.1.0"]);
    }

    /// <summary>Les textes des fonctionnalités partent avec leur langue, et le rapport les nomme.</summary>
    [UnixPowerShellTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Remove_TakesTheTextsOfTheFeatures(bool isRefused)
    {
        French();
        if (isRefused)
        {
            File.WriteAllText(State("refus"), NotepadWow64);
        }

        var result = Run(ImageTargetKind.Install, LanguagePlanner.Add, p => p.Languages.Remove = ["fr-FR"]);

        Assert.Equal(!isRefused, result.Succeeded);
        Assert.Equal(
            ["/Remove-Package /PackageName:" + Pack, "/Remove-Capability /CapabilityName:Language.OCR~~~fr-FR~0.0.1.0", "/Remove-Capability /CapabilityName:Language.Basic~~~fr-FR~0.0.1.0", "/Remove-Package /PackageName:" + Notepad, "/Remove-Package /PackageName:" + NotepadWow64],
            Calls);
        Assert.Contains(("removed", Notepad, null), Report(result));
        Assert.Contains((isRefused ? "refused" : "removed", NotepadWow64, isRefused ? "DISM : 87" : null), Report(result));
        Assert.Contains(("removed", "fr-FR", null), Report(result));
    }

    /// <summary>
    /// DISM garde le module, pour une cause connue (maintenance à finir, langue du système) ou non : rien d'autre ne part, l'étape échoue et le
    /// rapport le dit. S'il l'accepte, tout part.
    /// </summary>
    [UnixPowerShellTheory]
    [InlineData("fichier", false)]
    [InlineData("paquet", false)]
    [InlineData("système", false)]
    [InlineData("autre", false)]
    [InlineData("fichier", true)]
    [InlineData("système", true)]
    public void Remove_WhenDismKeepsThePack_LeavesTheLanguageWhole(string reason, bool isAccepted)
    {
        French();
        switch (reason)
        {
            case "fichier":
                Directory.CreateDirectory(Path.Combine(_root, "image", "Windows", "WinSxS"));
                File.WriteAllText(Path.Combine(_root, "image", "Windows", "WinSxS", "pending.xml"), "x");
                break;
            case "paquet":
                File.WriteAllText(State("attente"), Notepad);
                break;
            case "autre":
                File.WriteAllText(State("refus"), Pack);
                break;
            default:
                File.WriteAllText(State("langue"), "fr-FR");
                break;
        }

        if (isAccepted)
        {
            File.WriteAllText(State("accepte"), string.Empty);
        }

        var result = Run(ImageTargetKind.Install, LanguagePlanner.Add, p => p.Languages.Remove = ["fr-FR"]);

        Assert.Equal(isAccepted, result.Succeeded);
        Assert.Equal("/Remove-Package /PackageName:" + Pack, Calls[0]);
        Assert.Equal(isAccepted ? 5 : 1, Calls.Length);
        if (!isAccepted)
        {
            var (status, name, detail) = Assert.Single(Report(result));
            Assert.Equal(("refused", "fr-FR"), (status, name));
            Assert.Equal(
                reason switch
                {
                    "système" => "rien n'a été retiré : c'est la langue du système (DISM : 87)",
                    "autre" => "rien n'a été retiré (DISM : 87)",
                    _ => "rien n'a été retiré : l'image a une maintenance à finir à son premier démarrage (DISM : 47)",
                },
                detail);
        }
    }

    /// <summary>Une langue gardée n'empêche pas les autres de partir ; ce qui est parti avec un module n'est pas un refus.</summary>
    [UnixPowerShellFact]
    public void Remove_ALanguageThatStays_DoesNotKeepTheOthers()
    {
        French();
        var spanish = Pack.Replace("fr-FR", "es-ES", StringComparison.Ordinal);
        File.WriteAllText(State("langue"), "en-US");
        File.WriteAllText(State("refus"), spanish);
        File.WriteAllText(State("ensemble"), string.Empty);

        var result = Run(ImageTargetKind.Install, LanguagePlanner.Add, p => p.Languages.Remove = ["es-ES", "fr-FR"]);

        Assert.False(result.Succeeded);
        Assert.Equal(["/Remove-Package /PackageName:" + Pack, "/Remove-Package /PackageName:" + spanish], Calls[..2]);
        Assert.DoesNotContain(Calls[2..], c => c.Contains("~es-ES~", StringComparison.Ordinal));
        Assert.Equal(["es-ES"], Report(result).Where(l => l.Status == "refused").Select(l => l.Name));
        Assert.Equal(["fr-FR", "Language.OCR~~~fr-FR~0.0.1.0", "Language.Basic~~~fr-FR~0.0.1.0", Notepad, NotepadWow64], Report(result).Where(l => l.Status == "removed").Select(l => l.Name));
    }

    /// <summary>
    /// Avec <c>components.unhidePackages</c>, DISM montre trois paquets « LanguagePack » par langue (noms lus dans une vraie image). Un seul est son
    /// module : un autre, parti avec lui ou refusé, ne fait pas dire que la langue est restée.
    /// </summary>
    [UnixPowerShellTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Remove_OnlyTheMainPack_DecidesForTheLanguage(bool leavesTogether)
    {
        const string wrapper = "Microsoft-Windows-Client-LanguagePack-Package-Wrapper~31bf3856ad364e35~amd64~fr-FR~10.0.26100.6584";
        const string foundation = "Microsoft-Windows-WindowsFoundation-LanguagePack-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.1";
        French();
        File.WriteAllLines(State("paquets"), [wrapper, .. File.ReadAllLines(State("paquets")), foundation]);
        File.WriteAllText(State(leavesTogether ? "ensemble" : "refus"), leavesTogether ? string.Empty : foundation);

        var result = Run(ImageTargetKind.Install, LanguagePlanner.Add, p => p.Languages.Remove = ["fr-FR"]);

        string[] features = ["Language.OCR~~~fr-FR~0.0.1.0", "Language.Basic~~~fr-FR~0.0.1.0"];
        Assert.Equal(leavesTogether, result.Succeeded);
        Assert.Equal(
            leavesTogether ? ["fr-FR", .. features, wrapper, Notepad, NotepadWow64, foundation] : ["fr-FR", .. features, wrapper, Notepad, NotepadWow64],
            Report(result).Where(l => l.Status == "removed").Select(l => l.Name));
        Assert.Equal(leavesTogether ? [] : [(foundation, "DISM : 87")], Report(result).Where(l => l.Status == "refused").Select(l => (l.Name, l.Detail)));

        // Ce qui est parti avec le module n'est plus demandé à DISM.
        Assert.Equal(leavesTogether ? 3 : 7, Calls.Length);
        Assert.Equal("/Remove-Package /PackageName:" + Pack, Calls[0]);
    }

    /// <summary>
    /// Sans module, l'application est l'interface de la langue : si DISM la garde, ses composants restent. À côté d'un module, elle ne décide de rien.
    /// </summary>
    [UnixPowerShellTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Remove_AnInterfaceThatIsAnApplication_LeavesWhole_OrNotAtAll(bool hasPack, bool isRefused)
    {
        French();
        var tag = hasPack ? "fr-FR" : "ca-ES";
        var app = $"Microsoft.LanguageExperiencePack{tag}_26100.1.1.0_neutral__8wekyb3d8bbwe";
        File.WriteAllLines(State("applis"), [app, "Microsoft.Paint_1.0_neutral__8wekyb3d8bbwe"]);
        File.WriteAllLines(State("capacites"), [$"Language.Basic~~~{tag}~0.0.1.0", $"Language.OCR~~~{tag}~0.0.1.0"]);
        if (isRefused)
        {
            File.WriteAllText(State("refus"), app);
        }

        var result = Run(ImageTargetKind.Install, LanguagePlanner.Add, p => p.Languages.Remove = [tag]);

        string[] whole = [tag, $"Language.OCR~~~{tag}~0.0.1.0", $"Language.Basic~~~{tag}~0.0.1.0", .. hasPack ? [Notepad, NotepadWow64] : (string[])[]];
        Assert.Equal(!isRefused, result.Succeeded);
        Assert.Equal(
            hasPack && !isRefused ? [.. whole, app] : hasPack || !isRefused ? whole : [],
            Report(result).Where(l => l.Status == "removed").Select(l => l.Name));
        Assert.Equal(
            !isRefused ? [] : hasPack ? [(app, "DISM : 87")] : [(tag, "rien n'a été retiré (DISM : 87)")],
            Report(result).Where(l => l.Status == "refused").Select(l => (l.Name, l.Detail)));
        Assert.Equal(isRefused && !hasPack, Calls.Length == 1);
    }

    /// <summary>
    /// Windows Server 2012 R2 n'a pas de fonctionnalités à la demande, ni Server Core d'applications : DISM en refuse la liste, qui ne lui est pas
    /// demandée. Une liste d'applications refusée sans raison connue ne retient pas les langues non plus.
    /// </summary>
    [UnixPowerShellTheory]
    [InlineData(9600, "Server", "Get-Capabilities")]
    [InlineData(20348, "Server Core", "Get-ProvisionedAppxPackages")]
    [InlineData(20348, "Server", "Get-ProvisionedAppxPackages")]
    public void Remove_AWindowsWithoutAppsOrCapabilities_LosesItsLanguages(int build, string installation, string refused)
    {
        French();
        File.WriteAllText(State("sans"), refused);

        var result = Run(
            ImageTargetKind.Install,
            LanguagePlanner.Add,
            p => p.Languages.Remove = ["fr-FR"],
            info: new WimImageInfo { Index = 1, Name = "Windows Server", Build = build, EditionId = "ServerStandard", InstallationType = installation, Languages = ["es-ES", "fr-FR"] });

        Assert.True(result.Succeeded, result.Output);
        Assert.Contains("/Remove-Package /PackageName:" + Pack, Calls);
        Assert.Contains("/Remove-Package /PackageName:" + Notepad, Calls);
        Assert.Equal(build != 9600, Calls.Contains("/Remove-Capability /CapabilityName:Language.Basic~~~fr-FR~0.0.1.0"));
        Assert.Equal((build, installation) == (20348, "Server"), result.Output.Contains("Applications non lues", StringComparison.Ordinal));
    }

    [UnixPowerShellFact]
    public void Apps_AreProvisionedWithTheirLicense()
    {
        AddSource(@"LocalExperiencePack\ca-es\LanguageExperiencePack.ca-ES.Neutral.appx", @"LocalExperiencePack\ca-es\License.xml");

        var result = Run(ImageTargetKind.Install, LanguagePlanner.Apps, p => p.Languages.Add = ["ca-ES"], build: 19045);

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal(["/Add-ProvisionedAppxPackage /PackagePath:/source/LocalExperiencePack/ca-es/LanguageExperiencePack.ca-ES.Neutral.appx /LicensePath:/source/LocalExperiencePack/ca-es/License.xml"], Calls);
    }

    /// <summary>« Add languages to WinRE » : lp.cab, les composants présents dans l'image, les polices, puis la synthèse vocale.</summary>
    [UnixPowerShellFact]
    public void WinPE_FollowsTheComponentsOfTheImage()
    {
        const string folder = @"Windows Preinstallation Environment\x64\WinPE_OCs\";
        AddSource(folder + @"ja-jp\lp.cab", folder + @"ja-jp\WinPE-WMI_ja-JP.cab", folder + @"ja-jp\WinPE-NetFX_ja-JP.cab", folder + "WinPE-FontSupport-ja-JP.cab", folder + "WinPE-Speech-TTS.cab", folder + "WinPE-Speech-TTS-ja-JP.cab",
            @"Windows Preinstallation Environment\arm64\WinPE_OCs\ja-jp\lp.cab");
        File.WriteAllLines(State("paquets"), ["WinPE-WMI-Package~31bf3856ad364e35~amd64~~10.0.26100.1", "WinPE-Rejuv-Package~31bf3856ad364e35~amd64~~10.0.26100.1"]);

        var result = Run(ImageTargetKind.WinRE, LanguagePlanner.Add, p =>
        {
            p.Languages.Add = ["ja-JP"];
            p.Languages.Default = "ja-JP";
            p.Languages.Recovery = true;
        });

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal(
            [
                "/Add-Package " + At("ja-jp/lp.cab"),
                "/Add-Package " + At("ja-jp/WinPE-WMI_ja-JP.cab"),
                "/Add-Package " + At("WinPE-FontSupport-ja-JP.cab"),
                "/Add-Package " + At("WinPE-Speech-TTS.cab"),
                "/Add-Package " + At("WinPE-Speech-TTS-ja-JP.cab"),
                "/Set-AllIntl:ja-JP",
            ],
            Calls);

        static string At(string file) => "/PackagePath:/source/Windows Preinstallation Environment/x64/WinPE_OCs/" + file;
    }

    [UnixPowerShellFact]
    public void WinPE_RefusedByDism_SaysTheCodeInTheReport()
    {
        AddSource(LanguageFiles.Media("de-DE"));
        File.WriteAllText(State("refus"), "Add-Package");

        var result = Run(ImageTargetKind.WinRE, LanguagePlanner.Add, p =>
        {
            p.Languages.Add = ["de-DE"];
            p.Languages.Recovery = true;
        });

        Assert.False(result.Succeeded);
        Assert.Contains("\"status\":\"refused\",\"name\":\"Allemand (Allemagne) (de-DE)\",\"detail\":\"DISM : 87\"", result.Output, StringComparison.Ordinal);
    }

    /// <summary>La langue n'est pas annoncée ajoutée quand DISM refuse celle d'un composant : le rapport nomme le paquet.</summary>
    [UnixPowerShellFact]
    public void WinPE_NamesTheComponentThatDismRefuses()
    {
        const string folder = @"Windows Preinstallation Environment\x64\WinPE_OCs\de-de\";
        AddSource(folder + "lp.cab", folder + "WinPE-WMI_de-DE.cab", folder + "WinPE-NetFx_de-DE.cab");
        File.WriteAllLines(State("paquets"), ["WinPE-WMI-Package~31bf3856ad364e35~amd64~~10.0.26100.1", "WinPE-NetFx-Package~31bf3856ad364e35~amd64~~10.0.26100.1"]);
        File.WriteAllText(State("refus"), "WinPE-WMI_de-DE");

        var result = Run(ImageTargetKind.WinRE, LanguagePlanner.Add, p =>
        {
            p.Languages.Add = ["de-DE"];
            p.Languages.Default = "de-DE";
            p.Languages.Recovery = true;
        });

        Assert.False(result.Succeeded);
        Assert.Equal([("refused", "Allemand (Allemagne) (de-DE)", "WinPE-WMI_de-DE.cab (DISM : 87)")], Report(result));
        Assert.Equal(4, Calls.Length);
        Assert.Equal("/Set-AllIntl:de-DE", Calls[^1]);
    }

    /// <summary>Une langue de Windows PE qu'aucune source n'a : les autres sont ajoutées, et l'étape échoue.</summary>
    [UnixPowerShellFact]
    public void WinPE_AMissingLanguage_FailsTheStep_AfterTheOthers()
    {
        AddSource(LanguageFiles.Media("es-ES"));

        var result = Run(ImageTargetKind.WinRE, LanguagePlanner.Add, p =>
        {
            p.Languages.Add = ["de-DE", "es-ES"];
            p.Languages.Default = "de-DE";
            p.Languages.Recovery = true;
        });

        Assert.False(result.Succeeded);
        Assert.Contains(("notFound", "Allemand (Allemagne) (de-DE)"), Report(result).Select(r => (r.Status, r.Name)));
        Assert.Contains(("added", "Espagnol (Espagne) (es-ES)"), Report(result).Select(r => (r.Status, r.Name)));
        Assert.DoesNotContain(Calls, c => c.StartsWith("/Set-AllIntl", StringComparison.Ordinal));
    }

    /// <summary>Sans textes, une langue ne devient celle du programme d'installation que si le preset la nomme ; l'étape échoue dans tous les cas.</summary>
    [UnixPowerShellTheory]
    [InlineData("de-DE", new[] { "/Gen-LangINI /Distribution:/media", "/Set-SetupUILang:de-DE /Distribution:/media" })]
    [InlineData("ca-ES", new[] { "/Gen-LangINI /Distribution:/media" })]
    public void Setup_WithoutTexts_OnlyFollowsTheNamedDefault(string main, string[] calls)
    {
        var french = Path.Combine(_root, "media", "sources", "fr-FR", "setup.exe.mui");
        Directory.CreateDirectory(Path.GetDirectoryName(french)!);
        File.WriteAllText(french, "x");
        Directory.CreateDirectory(Path.Combine(_root, "image", "sources"));
        AddSource(LanguageFiles.Media("de-DE", "es-ES"));

        var result = Run(ImageTargetKind.BootSetup, LanguagePlanner.Setup, p =>
        {
            p.Languages.Add = ["de-DE", "es-ES"];
            p.Languages.Default = main;
            p.Languages.Setup = true;
        });

        Assert.False(result.Succeeded);
        Assert.Contains(("notFound", "Allemand (Allemagne) (de-DE)", "Textes du programme d'installation"), Report(result));
        Assert.Equal(calls, Calls);
        Assert.True(File.Exists(Path.Combine(_root, "image", "sources", "lang.ini")));
    }

    /// <summary>L'édition passe à l'allemand sans changer le programme d'installation : lang.ini garde une langue dont le support a les textes.</summary>
    [UnixPowerShellTheory]
    [InlineData("fr-FR", "/Set-SetupUILang:fr-FR /Distribution:/media")]
    [InlineData("de-DE", null)]
    [InlineData(null, null)]
    public void Media_KeepsADefaultLanguageThatHasTexts(string? texts, string? expected)
    {
        if (texts is not null)
        {
            var file = Path.Combine(_root, "media", "sources", texts, "setup.exe.mui");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "x");
        }

        File.WriteAllLines(State("ini"), ["fr-FR = 0", "de-DE = 3"]);
        var preset = new Preset { Name = "Test" };
        preset.Languages.Add = ["de-DE"];
        preset.Languages.Default = "de-DE";
        var request = TestContexts.IsoRequest([1]);
        request.KnownImages = [TestContexts.Windows11Pro(1)];
        var plan = new PlanBuilder(new TestTools { DismPath = Dism() }).Build(preset, request);
        var step = plan.Steps.Single(s => s.Id.Contains("languages.media", StringComparison.Ordinal));
        var script = Assert.IsType<PowerShellAction>(step.Actions[0]).Script.Replace(plan.Layout.MediaDirectory, Path.Combine(_root, "media"), StringComparison.Ordinal);

        var result = PwshRunner.Run(script);

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal(["/Gen-LangINI /Distribution:/media", .. expected is null ? [] : (string[])[expected]], Calls);
    }

    [UnixPowerShellFact]
    public void Setup_CopiesTheTextsOfTheImage_AndTheSameLangIni()
    {
        foreach (var (folder, file) in new[] { ("de-DE", "setup.exe.mui"), ("fr-FR", "setup.exe.mui") })
        {
            var path = Path.Combine(_root, "image", "sources", folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, folder);
        }

        AddSource(LanguageFiles.Media("de-DE"));
        var result = Run(ImageTargetKind.BootSetup, LanguagePlanner.Setup, p =>
        {
            p.Languages.Add = ["de-DE"];
            p.Languages.Default = "de-DE";
            p.Languages.Setup = true;
        });

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal("de-DE", File.ReadAllText(Path.Combine(_root, "media", "sources", "de-DE", "setup.exe.mui")));
        Assert.Equal(["/Gen-LangINI /Distribution:/media", "/Set-SetupUILang:de-DE /Distribution:/media"], Calls);
        var ini = File.ReadAllBytes(Path.Combine(_root, "media", "sources", "lang.ini"));
        Assert.Equal(ini, File.ReadAllBytes(Path.Combine(_root, "image", "sources", "lang.ini")));
    }

    [UnixPowerShellFact]
    public void Media_NamesTheLanguagesOfEveryEdition()
    {
        var preset = new Preset { Name = "Test" };
        preset.Languages.Add = ["de-DE", "es-ES"];
        preset.Languages.Layout = LanguageLayout.ImagePerLanguage;
        var request = TestContexts.IsoRequest([1]);
        request.KnownImages = [TestContexts.Windows11Pro(1)];
        var plan = new PlanBuilder(new TestTools { DismPath = Dism() }).Build(preset, request);
        var step = plan.Steps.Single(s => s.Id.Contains("languages.media", StringComparison.Ordinal));
        var script = ((PowerShellAction)step.Actions[0]).Script.Replace(plan.Layout.MediaDirectory, Path.Combine(_root, "media"), StringComparison.Ordinal);

        var result = PwshRunner.Run(script);

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal(["/Gen-LangINI /Distribution:/media"], Calls);
        Assert.Equal(
            "[Available UI Languages]\r\nfr-FR = 3\r\nde-DE = 0\r\nes-ES = 0\r\n\r\n[Fallback Languages]\r\nfr-FR = en-us\r\n",
            File.ReadAllText(Path.Combine(_root, "media", "sources", "lang.ini")));
    }

    [UnixPowerShellFact]
    public void ACapabilityThatDismRefuses_StopsTheStep()
    {
        AddSource(LanguageFiles.Media("de-DE"));
        var result = Run(ImageTargetKind.Install, c => [LanguagePlanner.Capabilities(c, ["Rsat.refus~~~~0.0.1.0", "OpenSSH.Server~~~~0.0.1.0"], PlanPhase.Updates)], _ => { });

        Assert.False(result.Succeeded);
        Assert.Equal(2, Calls.Length);
        Assert.Contains("Rsat.refus", result.Output, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"added\",\"name\":\"Serveur OpenSSH\"", result.Output, StringComparison.Ordinal);
    }
}
