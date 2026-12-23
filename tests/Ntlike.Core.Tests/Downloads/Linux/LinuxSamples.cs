namespace Ntlike.Core.Tests.Downloads.Linux;

/// <summary>
/// Pages d'éditeurs. Celles d'Ubuntu et de NixOS (<c>TestData/Linux/downloads</c>) sont de vraies pages, raccourcies ; les autres sont des
/// exemples écrits ici d'après le format de l'éditeur, avec des empreintes inventées.
/// </summary>
internal static class LinuxSamples
{
    public static readonly string A = new('a', 64);
    public static readonly string B = new('b', 64);
    public static readonly string C512 = new('c', 128);

    public static string Real(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "Linux", "downloads", name));

    /// <summary>Exemple : page de dossier de nginx, avec des tailles en octets.</summary>
    public static string Nginx(params (string Name, string Size)[] entries) =>
        "<html><head><title>Index of /</title></head><body><h1>Index of /</h1><hr><pre><a href=\"../\">../</a>\r\n"
        + string.Concat(entries.Select(e => $"<a href=\"{e.Name}\">{e.Name}</a>                 14-Mar-2026 09:26                {e.Size}\r\n"))
        + "</pre><hr></body></html>";

    /// <summary>Exemple : page de dossier d'Apache, en table.</summary>
    public static string Apache(params (string Name, string Size)[] entries) =>
        "<table><tr><th><a href=\"?C=N;O=D\">Name</a></th></tr><tr><td><a href=\"/pub/\">Parent Directory</a></td><td>&nbsp;</td></tr>"
        + string.Concat(entries.Select(e => $"<tr><td><a href=\"{e.Name}\">{e.Name}</a></td><td align=\"right\">2026-03-14 09:26  </td><td align=\"right\">{e.Size}</td></tr>\n"))
        + "</table>";

    /// <summary>Exemple : <c>releases.json</c> de Fedora.</summary>
    public static string Fedora => $$"""
        [
          {"version":"44","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/44/Workstation/x86_64/iso/Fedora-Workstation-Live-44-1.7.x86_64.iso","variant":"Workstation","subvariant":"Workstation","sha256":"{{A}}","size":"2700000000"},
          {"version":"44","arch":"aarch64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/44/Server/aarch64/iso/Fedora-Server-dvd-aarch64-44-1.7.iso","variant":"Server","subvariant":"Server","sha256":"{{B}}","size":"2500000000"},
          {"version":"43","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/43/KDE/x86_64/iso/Fedora-KDE-Desktop-Live-43-1.6.x86_64.iso","variant":"KDE","subvariant":"KDE","sha256":"bad","size":"0"},
          {"version":"44","arch":"x86_64","link":"http://download.fedoraproject.org/x/Fedora-Insecure.iso"},
          {"version":"44","arch":"x86_64"}
        ]
        """;

    /// <summary>Exemple : <c>archlinux.org/releng/releases/json/</c>.</summary>
    public static string Arch => $$"""
        {"version":1,"latest_version":"2026.12.01","releases":[
          {"release_date":"2026-12-01","version":"2026.12.01","available":true,"iso_url":"/iso/2026.12.01/archlinux-2026.12.01-x86_64.iso","sha256_sum":"{{A}}","kernel_version":"6.18.1"},
          {"release_date":"2019-01-01","version":"2019.01.01","available":false,"iso_url":"/iso/2019.01.01/archlinux-2019.01.01-x86_64.iso","sha256_sum":null}
        ]}
        """;

    /// <summary>Exemple : <c>file-info.json</c> de Manjaro.</summary>
    public static string Manjaro => """
        {"official":{"plasma":{"image":"https://download.manjaro.org/plasma/26.0/manjaro-plasma-26.0-260101-linux618.iso","minimal":{"image":"https://download.manjaro.org/plasma/26.0/manjaro-plasma-26.0-minimal-260101-linux618.iso"}}},
         "community":{"sway":{"image":"ftp://example.org/x.iso"}}}
        """;

    /// <summary>Exemple : description d'une image de Pop!_OS.</summary>
    public static string PopOs => $$"""
        {"version":"24.04","url":"https://iso.pop-os.org/24.04/amd64/generic/12/pop-os_24.04_amd64_generic_12.iso","size":3000000000,"sha_sum":"{{A}}","channel":"generic","build":"12","urgent":false}
        """;

    /// <summary>Exemple : <c>latest-releases.yaml</c> d'Alpine.</summary>
    public static string Alpine => $"""
        ---
        -
          title: "Standard"
          desc: |
            Alpine as it was intended.
            file: not-a-property.iso
          branch: v3.23
          arch: x86_64
          version: 3.23.2
          flavor: alpine-standard
          file: alpine-standard-3.23.2-x86_64.iso
          iso: alpine-standard-3.23.2-x86_64.iso
          date: 2026-12-17
          size: 365953024
          sha256: {A}
          sha512: {C512}
        -
          title: "Mini root filesystem"
          file: alpine-minirootfs-3.23.2-x86_64.tar.gz
          size: 3700000
          sha256: "{B}"
        """;

    /// <summary>Exemple : <c>CHECKSUM</c> au format de BSD, avec les tailles en commentaire.</summary>
    public static string Bsd(string name, long size, string hash) => $"-----BEGIN PGP SIGNED MESSAGE-----\nHash: SHA256\n\n# {name}: {size} bytes\nSHA256 ({name}) = {hash}\n-----BEGIN PGP SIGNATURE-----\n";
}
