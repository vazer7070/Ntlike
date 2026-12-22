using System.Buffers.Binary;
using Ntlike.App.Services;
using Ntlike.App.Services.Unattend;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Unattend;

public class UnattendServicesTests
{
    [Theory]
    [InlineData("<Password><Value>abc</Value><PlainText>true</PlainText></Password>", "<Password><Value>*</Value><PlainText>true</PlainText></Password>")]
    [InlineData("<AdministratorPassword>\r\n  <Value>YWJj</Value>\r\n</AdministratorPassword>", "<AdministratorPassword>\r\n  <Value>*</Value>\r\n</AdministratorPassword>")]
    [InlineData("<Credentials><Domain>D</Domain><Password>abc</Password></Credentials>", "<Credentials><Domain>D</Domain><Password>*</Password></Credentials>")]
    [InlineData("<MachinePassword>abc</MachinePassword>", "<MachinePassword>*</MachinePassword>")]
    [InlineData("<AccountData>AAEC</AccountData>", "<AccountData>*</AccountData>")]
    [InlineData("<Password><Value></Value></Password><Name>abc</Name>", "<Password><Value></Value></Password><Name>abc</Name>")]
    public void Les_mots_de_passe_d_un_fichier_sont_masques(string xml, string expected) =>
        Assert.Equal(expected.Replace("*", BuildService.PreviewSecret, StringComparison.Ordinal), AnswerFileMask.Apply(xml));

    [Theory]
    [InlineData("", false)]
    [InlineData("texte", false)]
    [InlineData("<component/>", false)]
    [InlineData("<autre name=\"X\"/>", false)]
    [InlineData("<settings pass=\"inconnue\"><component name=\"X\"/></settings>", false)]
    [InlineData("<!DOCTYPE a><component name=\"X\"/>", false)]
    [InlineData("<component name=\"X\" xmlns:wcm=\"http://schemas.microsoft.com/WMIConfig/2002/State\"/><component name=\"Y\"/>", true)]
    [InlineData("<component name=\"X\"><Item wcm:action=\"add\">1</Item></component>", true)]
    [InlineData("<settings pass=\"specialize\"><component name=\"X\"/></settings>", true)]
    public void Un_fragment_est_controle(string xml, bool isValid) =>
        Assert.Equal(isValid, FragmentXml.Check(xml, out _) is null);

    [Theory]
    [InlineData(DiskLayoutKind.UefiGpt)]
    [InlineData(DiskLayoutKind.UefiGptWithRecovery)]
    [InlineData(DiskLayoutKind.BiosMbr)]
    [InlineData(DiskLayoutKind.BiosMbrWithRecovery)]
    public void Les_dispositions_automatiques_se_relisent(DiskLayoutKind layout)
    {
        var plan = PartitionPlan.From(new UnattendOptions { DiskLayout = layout, DiskId = 3 });
        var fragment = new UnattendFragment { Pass = UnattendPass.WindowsPE, Xml = plan.ToXml() };

        Assert.Null(FragmentXml.Check(fragment.Xml, out _));
        Assert.True(PartitionPlan.IsDiskFragment(fragment));
        var read = PartitionPlan.TryRead(fragment);
        Assert.NotNull(read);
        Assert.Equal((plan.DiskId, plan.WipeDisk), (read.DiskId, read.WipeDisk));
        Assert.Equal(plan.Partitions, read.Partitions);
    }

    [Fact]
    public void Un_reglage_inconnu_n_est_pas_perdu()
    {
        var xml = PartitionPlan.From(new UnattendOptions()).ToXml();
        Assert.Null(PartitionPlan.TryRead(new UnattendFragment { Pass = UnattendPass.WindowsPE, Xml = xml.Replace("<DiskConfiguration>", "<DiskConfiguration><DisableEncryptedDiskProvisioning>true</DisableEncryptedDiskProvisioning>", StringComparison.Ordinal) }));
        Assert.False(PartitionPlan.IsDiskFragment(new UnattendFragment { Pass = UnattendPass.Specialize, Xml = xml }));
    }

    [Fact]
    public void La_commande_djoin_contient_toutes_les_options()
    {
        var request = new OfflineJoinRequest("corp.contoso.local", "PC-1", @"D:\Mes fichiers\pc.txt")
        {
            OrganizationalUnit = "OU=Postes fixes,DC=corp",
            DomainController = "dc1",
            Reuse = true,
            RootCertificates = true,
            CertificateTemplate = "Machine",
            PolicyNames = "Base;VPN",
        };
        Assert.Equal(
            "/provision /domain corp.contoso.local /machine PC-1 /machineou \"OU=Postes fixes,DC=corp\" /dcname dc1 /reuse /rootcacerts /certtemplate Machine "
            + "/policynames Base;VPN /savefile \"D:\\Mes fichiers\\pc.txt\"",
            request.Arguments);
    }

    [Fact]
    public void Une_reponse_DNS_SRV_est_lue()
    {
        var query = SrvLookup.CreateQuery(0x1234, "_ldap._tcp.dc._msdcs.corp.local");
        byte[] target = [3, (byte)'d', (byte)'c', (byte)'1', 0xC0, 33];
        byte[] answer = [0xC0, 12, 0, 33, 0, 1, 0, 0, 0, 60, 0, (byte)(6 + target.Length), 0, 5, 0, 100, 1, 0x85, .. target];
        byte[] response = [.. query, .. answer];
        response[2] = 0x81;
        response[3] = 0x80;
        response[7] = 1;

        // Le renvoi désigne le « corp » de la question.
        response[^1] = (byte)(12 + 6 + 5 + 3 + 7);
        Assert.Equal([new SrvRecord(5, 100, 389, "dc1.corp.local")], SrvLookup.ReadResponse(response, 0x1234));

        Assert.Null(SrvLookup.ReadResponse(response, 0x9999));
        Assert.Null(SrvLookup.ReadResponse(response.AsSpan(0, response.Length - 4), 0x1234));
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2), 0x8183);
        Assert.Empty(SrvLookup.ReadResponse(response, 0x1234)!);
    }
}
