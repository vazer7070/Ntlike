using System.Reflection;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Deploy;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.Shared;

/// <summary>
/// Champs dont le preset ne garde pas les espaces : le texte tapé reste dans le champ. WPF relit la propriété à chaque frappe, comme
/// <see cref="Type"/> ; <c>Ntlike.Gui.Tests.TypingTests</c> parcourt tous les champs de la vraie fenêtre.
/// </summary>
public class TypingTests
{
    [Theory]
    [InlineData("Server.OAuthClientId")]
    [InlineData("Server.CaFingerprint")]
    [InlineData("Server.ServerUrl")]
    [InlineData("Registration.Slug")]
    [InlineData("Registration.ProductKey")]
    [InlineData("Capture.HostName")]
    [InlineData("Capture.NodeSsh.Host")]
    [InlineData("Drivers.ServerDirectory")]
    [InlineData("Drivers.Ssh.Host")]
    [InlineData("Drivers.Ssh.Fingerprint")]
    [InlineData("Client.DownloadUrl")]
    [InlineData("Client.Sha256")]
    [InlineData("Client.ServerAddress")]
    [InlineData("Files.EntryName")]
    [InlineData("Files.FilesBaseUrl")]
    [InlineData("Menu.BiosExitType.Text")]
    public void FogFields_KeepWhatIsTyped(string path)
    {
        using var host = new FogHost();
        Assert.Equal("ab cd, e; f ", Type(host.Page, path, "ab cd, e; f "));
        host.Page.Server.Reload();
        host.Page.Drivers.Reload();
        Assert.Equal("autre", Type(host.Page, path, "autre"));
    }

    [Theory]
    [InlineData("ServerAddress")]
    [InlineData("Subnet")]
    [InlineData("SubnetMask")]
    [InlineData("RangeStart")]
    [InlineData("RangeEnd")]
    [InlineData("Gateway")]
    [InlineData("HttpBootUrl")]
    public void PxeFields_KeepWhatIsTyped(string property)
    {
        using var host = new FogHost();
        Assert.Equal("ab cd, e; f ", Type(host.Pxe, property, "ab cd, e; f "));
        Assert.Equal("ab cd, e; f", typeof(PxeOptions).GetProperty(property)!.GetValue(host.Host.Session.Preset.Deployment.Pxe));
    }

    [Theory]
    [InlineData("1.1.1.1; 8.8.8.8")]
    [InlineData("1.1.1.1, 8.8.8.8")]
    [InlineData("1.1.1.1 8.8.8.8 ")]
    public void DnsServers_AreTypedOneAfterTheOther(string text)
    {
        using var host = new FogHost();
        var options = host.Host.Session.Preset.Deployment.Pxe;
        Assert.Equal(text, Type(host.Pxe, "DnsServers", text));
        Assert.Equal(["1.1.1.1", "8.8.8.8"], options.DnsServers);

        host.Host.Session.LoadPreset(new Preset { Deployment = { Pxe = { DnsServers = ["10.0.0.1", "10.0.0.2"] } } }, null);
        Assert.Equal("10.0.0.1; 10.0.0.2", host.Pxe.DnsServers);
    }

    [Fact]
    public void AddedTask_KeepsTheSpacesOfItsPaths()
    {
        using var host = new TestHost();
        var page = host.Get<TasksViewModel>();
        page.AddTaskCommand.Execute(null);
        var row = page.Additions[^1];
        var task = host.Session.Preset.Additions.Tasks[^1];

        Assert.Equal(@"\Contoso\Mise à jour ", Type(row, "Name", @"\Contoso\Mise à jour "));
        Assert.Equal(@"C:\Program Files\Contoso\agent.exe", Type(row, "Program", @"C:\Program Files\Contoso\agent.exe"));
        Assert.Equal(" 08:30", Type(row, "Time", " 08:30"));
        Assert.Equal((@"\Contoso\Mise à jour", @"C:\Program Files\Contoso\agent.exe", "08:30"), (task.Name, task.Program, task.Time));
        Assert.Null(row.FindProblem());

        row.UsesXml = true;
        Assert.Equal(@"D:\Mes tâches\a.xml", Type(row, "XmlFile", @"D:\Mes tâches\a.xml"));
        Assert.Equal(@"D:\Mes tâches\a.xml", task.XmlFile);
    }

    [Fact]
    public void CopiedFile_KeepsTheSpacesOfItsPaths()
    {
        using var host = new TestHost();
        var files = host.Get<FilesViewModel>().Copies;
        files.AddEmptyCommand.Execute(null);

        Assert.Equal(@"D:\Mes images\logo.png", Type(files.Rows[0], "Source", @"D:\Mes images\logo.png"));
        Assert.Equal(@"Program Files\Contoso\", Type(files.Rows[0], "Destination", @"Program Files\Contoso\"));
        Assert.Equal(@"Program Files\Contoso\logo.png", files.Rows[0].ImagePath);
        Assert.Equal(@"""D:\Mes images\$OEM$""", Type(files, "OemFolder", @"""D:\Mes images\$OEM$"""));
        Assert.Equal(@"D:\Mes images\$OEM$", host.Session.Preset.Settings.OemFolder);
    }

    [Fact]
    public void VariableNames_KeepWhatIsTyped()
    {
        using var host = new FogHost();
        host.Page.Server.ApiToken.Kind = Ntlike.App.ViewModels.Deploy.FogSecretKind.Environment;
        Assert.Equal("MA VARIABLE ", Type(host.Page.Server.ApiToken, "Variable", "MA VARIABLE "));
        Assert.Equal("MA VARIABLE", host.Fog.ApiToken!.Data);
        Assert.Equal(SecretStorage.Environment, host.Fog.ApiToken.Storage);
    }

    /// <summary>Frappe caractère par caractère dans une propriété, relue à chaque fois ; renvoie le texte montré.</summary>
    private static string? Type(object target, string path, string text)
    {
        var names = path.Split('.');
        foreach (var name in names[..^1])
        {
            target = target.GetType().GetProperty(name)!.GetValue(target)!;
        }

        var property = target.GetType().GetProperty(names[^1], BindingFlags.Public | BindingFlags.Instance)!;
        property.SetValue(target, string.Empty);
        foreach (var character in text)
        {
            property.SetValue(target, (string?)property.GetValue(target) + character);
        }

        return (string?)property.GetValue(target);
    }
}
