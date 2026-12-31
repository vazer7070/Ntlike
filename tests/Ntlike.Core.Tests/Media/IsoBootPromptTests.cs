using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Media;

public sealed class IsoBootPromptTests
{
    /// <summary>Une ISO faite par Windows (IMAPI2) n'a que l'UDF : son image d'amorçage se trouve par l'enregistrement d'amorçage seul.</summary>
    [Theory]
    [InlineData("efisys.bin", true)]
    [InlineData("efisys_noprompt.bin", false)]
    [InlineData("efisys_noprompt_EX.bin", false)]
    public void Prompt_is_read_in_a_bootable_udf_iso_without_an_iso9660_tree(string boot, bool waits)
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-iso-");
        try
        {
            var udf = new TestUdf();
            foreach (var name in new[] { "efisys.bin", "efisys_noprompt.bin", "efisys_noprompt_EX.bin" })
            {
                udf.File("efi/microsoft/boot/" + name, Image(name));
            }

            var image = udf.ToBootableArray(Image(boot));

            // Le descripteur primaire ne mène à aucun dossier.
            image.AsSpan((16 * 2048) + 158, 16).Clear();
            var path = Path.Combine(folder.FullName, "essai.iso");
            File.WriteAllBytes(path, image);

            Assert.Equal(waits, PhysicalPlanInputs.Instance.WaitsForKey(path));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static byte[] Image(string name) => Encoding.ASCII.GetBytes(new string(name[^5], 3000) + name);
}
