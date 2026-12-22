using System.Text;

namespace Ntlike.Core.Tests.Downloads;

/// <summary>Catalogues d'essai, dans la forme des <c>products.xml</c> réels.</summary>
internal static class SampleCatalogs
{
    private const string Prefix = "26300.9711.261011-1601.26h2_ge_release_svc_refresh_";

    public static string Recent { get; } = Wrap(
        File(Prefix + "CLIENTCONSUMER_RET_x64FRE_fr-fr.esd", "fr-fr", "Core", "x64", new string('a', 64), size: 6_172_000_000),
        File(Prefix + "CLIENTCONSUMER_RET_x64FRE_fr-fr.esd", "fr-fr", "Professional", "x64", new string('a', 64), size: 6_172_000_000),
        File(Prefix + "CLIENTCONSUMER_RET_A64FRE_fr-fr.esd", "fr-fr", "Core", "ARM64", new string('c', 64)),
        File(Prefix + "CLIENTBUSINESS_VOL_x64FRE_en-us.esd", "en-us", "Enterprise", "x64", new string('d', 64)),
        File(Prefix + "CLIENTCHINA_RET_x64FRE_zh-cn.esd", "zh-cn", "CoreCountrySpecific", "x64", new string('e', 64)));

    /// <summary>Catalogue 1.0 : pas d'élément <c>MCT</c>, un fichier par édition, SHA-1, clé d'un fichier chiffré.</summary>
    public static string Old { get; } =
        "<PublishedMedia id=\"\" release=\"\"><Files>"
        + File("14393.0.160715-1616.RS1_RELEASE_CLIENTPRO_OEMRET_X64FRE_FR-FR.ESD", "fr-fr", "Core", "x64", sha1: new string('b', 40))
        + File("14393.0.160715-1616.RS1_RELEASE_CLIENTPRO_OEMRET_X64FRE_FR-FR.ESD", "fr-fr", "Professional", "x64", sha1: new string('b', 40))
        + File("14393.0.160715-1616.RS1_RELEASE_CLIENTEDUCATIONN_RET_X64FRE_FR-FR.ESD", "fr-fr", "EducationN", "x64", sha1: new string('c', 40))
        + File("14393.0.160715-1616.RS1_RELEASE_CLIENTENTERPRISE_VOL_X64FRE_FR-FR.ESD", "fr-fr", "Enterprise", "x64", sha1: new string('d', 40), key: "0702000000A4")
        + "</Files></PublishedMedia>";

    public static string Wrap(params string[] files) =>
        "<MCT><Catalogs><Catalog version=\"2.1\"><PublishedMedia id=\"\" release=\"\"><Files>" + string.Concat(files)
        + "</Files></PublishedMedia></Catalog></Catalogs></MCT>";

    public static string File(
        string name,
        string language,
        string edition,
        string architecture,
        string? sha256 = null,
        string? sha1 = null,
        long size = 5_000_000_000,
        string? key = null,
        string folder = "2752553b-abca-4e7e-8810-42593139dcfe",
        string host = "http://dl.delivery.mp.microsoft.com") =>
        $"""
        <File id="">
          <FileName>{name}</FileName><LanguageCode>{language}</LanguageCode><Language>x</Language><Edition>{edition}</Edition>
          <Architecture>{architecture}</Architecture><Size>{size}</Size>{(sha1 is null ? null : $"<Sha1>{sha1}</Sha1>")}{(sha256 is null ? null : $"<Sha256>{sha256}</Sha256>")}
          <FilePath>{host}/filestreamingservice/files/{folder}/{name}</FilePath>{(key is null ? "<Key />" : $"<Key>{key}</Key>")}
          <Architecture_Loc>%ARCH_64%</Architecture_Loc><Edition_Loc>%CLIENT%</Edition_Loc><IsRetailOnly>False</IsRetailOnly>
        </File>
        """;

    /// <summary>CAB non compressé contenant un seul fichier.</summary>
    public static byte[] Cabinet(string name, byte[] content)
    {
        const int Block = 32768;
        var blocks = content.Chunk(Block).ToList();
        var nameBytes = Encoding.ASCII.GetBytes(name + "\0");
        var filesOffset = 36 + 8;
        var dataOffset = filesOffset + 16 + nameBytes.Length;
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        writer.Write("MSCF"u8);
        writer.Write(0);
        writer.Write(dataOffset + blocks.Sum(b => 8 + b.Length));
        writer.Write(0);
        writer.Write(filesOffset);
        writer.Write(0);
        writer.Write((byte)3);
        writer.Write((byte)1);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write(dataOffset);
        writer.Write((ushort)blocks.Count);
        writer.Write((ushort)0);
        writer.Write(content.Length);
        writer.Write(0);
        writer.Write((ushort)0);
        writer.Write((ushort)0x5C21);
        writer.Write((ushort)0);
        writer.Write((ushort)0x20);
        writer.Write(nameBytes);
        foreach (var block in blocks)
        {
            writer.Write(0);
            writer.Write((ushort)block.Length);
            writer.Write((ushort)block.Length);
            writer.Write(block);
        }

        return memory.ToArray();
    }
}
