using Ntlike.App.Services.Remove;

namespace Ntlike.App.Tests.ViewModels.Remove;

public class RemovalListEditorTests
{
    private static readonly RemovalUnit[] Universe =
        [.. new[] { "Microsoft.BingNews", "Microsoft.BingWeather", "Microsoft.Paint", "Contoso.App" }.Select(n => RemovalListEditor.Unit(n))];

    private static RemovalTarget Target(string name) => new([name], Universe.Where(u => u.Name == name).ToList());

    private static RemovalState State(string name, IEnumerable<string> list, params BundlePatterns[] bundles) =>
        RemovalListEditor.Evaluate(Target(name), new RemovalRules(list, bundles)).State;

    [Fact]
    public void Un_motif_de_conservation_l_emporte_quelle_que_soit_sa_position()
    {
        Assert.Equal(RemovalState.Kept, State("Microsoft.Paint", ["!Microsoft.Paint", "*"]));
        Assert.Equal(RemovalState.Kept, State("Microsoft.Paint", ["*", " ! microsoft.paint "]));
        Assert.Equal(RemovalState.Removed, State("Contoso.App", ["*", "!Microsoft.Paint"]));
        Assert.Equal(RemovalState.None, State("Contoso.App", ["", "!", "Microsoft.*"]));
    }

    [Fact]
    public void Un_motif_du_preset_conserve_face_a_un_ensemble()
    {
        var bundle = new BundlePatterns("Actualités", ["Microsoft.Bing*"]);
        Assert.Equal(new RemovalVerdict(RemovalState.Removed, Bundle: "Actualités"), RemovalListEditor.Evaluate(Universe[0], new RemovalRules([], [bundle])));
        Assert.Equal(RemovalState.Kept, State("Microsoft.BingNews", ["!Microsoft.BingNews"], bundle));
    }

    [Fact]
    public void Retirer_puis_retablir_rend_la_liste_identique()
    {
        var list = new List<string> { "Contoso.App" };
        Assert.True(RemovalListEditor.Remove(list, [Target("Microsoft.Paint")], Universe, []));
        Assert.Equal(["Contoso.App", "Microsoft.Paint"], list);
        Assert.False(RemovalListEditor.Remove(list, [Target("Microsoft.Paint")], Universe, []));
        Assert.True(RemovalListEditor.Restore(list, [Target("Microsoft.Paint")], Universe, []));
        Assert.Equal(["Contoso.App"], list);
    }

    [Fact]
    public void Retablir_une_ligne_visee_par_un_motif_partage_la_conserve()
    {
        var list = new List<string> { "Microsoft.Bing*" };
        RemovalListEditor.Restore(list, [Target("Microsoft.BingNews")], Universe, []);
        Assert.Equal(["Microsoft.Bing*", "!Microsoft.BingNews"], list);
        Assert.Equal(RemovalState.Removed, State("Microsoft.BingWeather", list));

        RemovalListEditor.Remove(list, [Target("Microsoft.BingNews")], Universe, []);
        Assert.Equal(["Microsoft.Bing*"], list);
    }

    [Fact]
    public void Retablir_retire_un_motif_qui_ne_visait_que_la_ligne()
    {
        var list = new List<string> { "*Paint*" };
        RemovalListEditor.Restore(list, [Target("Microsoft.Paint")], Universe, []);
        Assert.Empty(list);
    }

    [Fact]
    public void Retirer_une_ligne_conservee_par_un_motif_partage_garde_les_autres()
    {
        var list = new List<string> { "*", "!Microsoft.Bing*" };
        RemovalListEditor.Remove(list, [Target("Microsoft.BingNews")], Universe, []);
        Assert.Equal(["*", "!Microsoft.BingWeather"], list);
    }

    [Fact]
    public void Retablir_un_lot_partiel_efface_les_exceptions()
    {
        var bing = new RemovalTarget(["Microsoft.Bing*"], [Universe[0], Universe[1]]);
        var list = new List<string> { "Microsoft.Bing*", "!Microsoft.BingNews", "Contoso.App" };
        RemovalListEditor.Restore(list, [bing], Universe, []);
        Assert.Equal(["Contoso.App"], list);
    }

    [Fact]
    public void Conserver_remplace_le_retrait_de_la_ligne()
    {
        var list = new List<string> { "Microsoft.Paint" };
        RemovalListEditor.KeepAll(list, [Target("Microsoft.Paint")], Universe, []);
        Assert.Equal(["!Microsoft.Paint"], list);
        Assert.False(RemovalListEditor.KeepAll(list, [Target("Microsoft.Paint")], Universe, []));
        RemovalListEditor.Restore(list, [Target("Microsoft.Paint")], Universe, []);
        Assert.Empty(list);
    }

    [Fact]
    public void Une_ligne_de_plusieurs_elements_est_partielle()
    {
        var bing = new RemovalTarget(["Microsoft.Bing*"], [Universe[0], Universe[1]]);
        var list = new List<string> { "Microsoft.BingNews" };
        Assert.Equal(RemovalState.Partial, RemovalListEditor.Evaluate(bing, new RemovalRules(list, [])).State);

        RemovalListEditor.Remove(list, [bing], Universe, []);
        Assert.Equal(["Microsoft.Bing*"], list);

        list.Add("!Microsoft.BingWeather");
        Assert.Equal(RemovalState.Partial, RemovalListEditor.Evaluate(bing, new RemovalRules(list, [])).State);
        RemovalListEditor.Remove(list, [bing], Universe, []);
        Assert.Equal(["Microsoft.Bing*"], list);
        RemovalListEditor.KeepAll(list, [bing], Universe, []);
        Assert.Equal(["!Microsoft.Bing*"], list);
    }
}
