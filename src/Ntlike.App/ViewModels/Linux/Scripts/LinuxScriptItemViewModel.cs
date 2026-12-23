using Ntlike.App.Services.PostSetup;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Linux.Scripts;

/// <summary>Script de <c>linux.scripts.items</c>.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Scripts.LinuxScriptItemView</c>.</remarks>
public sealed class LinuxScriptItemViewModel : TextOrFileItemViewModel
{
    private readonly LinuxScriptItem _model;
    private readonly ITextOrFileHost _host;
    private readonly IReadOnlyList<ISecretProtector> _protectors;

    public LinuxScriptItemViewModel(LinuxScriptItem model, ITextOrFileHost host, IReadOnlyList<ISecretProtector> protectors)
        : base(host)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _host = host;
        _protectors = protectors;
        SecretArguments = new("Arguments secrets", () => model.SecretArguments, v => model.SecretArguments = v, protectors, OnEdited)
        {
            ToolTip = "Une valeur, à la place de {secret} dans les arguments ; sinon ajoutée à la fin",
        };
        Conditions = new ConditionsViewModel(() => model.Conditions, v => model.Conditions = v, OnEdited, linux: true);
        SuccessExitCodes = Field("successExitCodes", new("Codes de réussite", () => ExitCodes.Format(model.SuccessExitCodes), ExitCodes.Set(v => model.SuccessExitCodes = v), OnEdited) { Placeholder = "0" });
        CreateFields(() => model.Name, v => model.Name = v, () => model.TimeoutMinutes, v => model.TimeoutMinutes = v);
        File.Placeholder = @"{preset}\scripts\reglages.sh";
    }

    /// <summary>Moments, dans l'ordre où ils arrivent.</summary>
    public static IReadOnlyList<Choice<LinuxScriptMoment>> AllMoments { get; } = Choices.ForEnum<LinuxScriptMoment>(m => m switch
    {
        LinuxScriptMoment.ImageStart => "Dans l'image, avant les modifications",
        LinuxScriptMoment.Image => "Dans l'image, après les modifications",
        LinuxScriptMoment.Build => "Sur le système qui construit",
        LinuxScriptMoment.Install => "Fin de l'installation",
        LinuxScriptMoment.FirstBoot => "Premier démarrage",
        _ => "Première session de chaque utilisateur",
    });

    private static readonly IReadOnlyList<string> Labels = [.. AllMoments.Select(m => m.Label)];

    public IReadOnlyList<Choice<LinuxScriptMoment>> Moments => AllMoments;

    public IReadOnlyList<Choice<RestartBehavior>> Restarts => PostSetupText.Restarts;

    public SecretFieldViewModel SecretArguments { get; }

    public ConditionsViewModel Conditions { get; }

    public TextFieldViewModel SuccessExitCodes { get; }

    public override object Model => _model;

    public override string Name => _model.Name;

    public override string Summary => Origin(string.IsNullOrWhiteSpace(_model.Content) && !string.IsNullOrWhiteSpace(_model.Path) ? "Fichier" : Program(_model.Content));

    public override int StageRank => PostSetupText.RankOf(AllMoments, _model.Moment);

    public override string StageLabel => PostSetupText.LabelOf(AllMoments, _model.Moment);

    public override IReadOnlyList<string> StageLabels => Labels;

    public override string StageCaption => "Moment";

    protected override string StageProperty => "moment";

    protected override bool AcceptsArguments => true;

    protected override string? PathValue { get => _model.Path; set => _model.Path = value; }

    /// <summary>Un script Linux dont les lignes finissent par CR LF ne s'exécute pas.</summary>
    protected override string? ContentValue { get => _model.Content; set => _model.Content = value?.ReplaceLineEndings("\n"); }

    protected override string? ArgumentsValue { get => _model.Arguments; set => _model.Arguments = value; }

    public override bool Enabled
    {
        get => _model.Enabled;
        set => Edit(_model.Enabled, value, v => _model.Enabled = v);
    }

    public LinuxScriptMoment Moment
    {
        get => _model.Moment;
        set
        {
            if (_model.Moment != value)
            {
                _model.Moment = value;
                OnPropertyChanged();
                OnRestaged();
            }
        }
    }

    public RestartBehavior RestartAfter
    {
        get => _model.RestartAfter;
        set => Edit(_model.RestartAfter, value, v => _model.RestartAfter = v);
    }

    /// <summary>Seul le premier démarrage peut être suivi d'un autre ; un choix déjà fait reste visible.</summary>
    public bool ShowRestart => _model.Moment == LinuxScriptMoment.FirstBoot || _model.RestartAfter != RestartBehavior.AtEnd;

    public bool NeedsNetwork
    {
        get => _model.NeedsNetwork;
        set => Edit(_model.NeedsNetwork, value, v => _model.NeedsNetwork = v);
    }

    public override bool ContinueOnError
    {
        get => _model.ContinueOnError;
        set => Edit(_model.ContinueOnError, value, v => _model.ContinueOnError = v);
    }

    public override void SetStageRank(int rank)
    {
        _model.Moment = AllMoments[rank].Value;
        OnPropertyChanged(nameof(Moment));
    }

    public override StagedItemViewModel Duplicate()
    {
        var copy = NtlikeJson.Clone(_model);
        copy.Name = $"{DisplayName} (copie)";
        return new LinuxScriptItemViewModel(copy, _host, _protectors);
    }

    protected internal override void Refresh()
    {
        base.Refresh();
        OnPropertyChanged(nameof(ShowRestart));
    }

    protected override void OnPathChanged(string path)
    {
    }

    /// <summary>Programme de la première ligne : « bash », « python3 ».</summary>
    private static string Program(string? content)
    {
        if (content?.StartsWith("#!", StringComparison.Ordinal) != true)
        {
            return "bash";
        }

        var words = content[2..].Split('\n')[0].Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries);
        var program = words.FirstOrDefault(w => !w.StartsWith('-') && !w.EndsWith("/env", StringComparison.Ordinal)) ?? "bash";
        return program[(program.LastIndexOf('/') + 1)..];
    }
}
