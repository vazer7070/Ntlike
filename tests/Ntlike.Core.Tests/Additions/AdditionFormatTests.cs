using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using Ntlike.Core.Additions;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Tests.Additions;

/// <summary>Formats binaires et textes de Windows produits ou lus par les ajouts.</summary>
public class AdditionFormatTests
{
    internal static byte[] Certificate(string name = "CN=Contoso Root", string? password = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2044, 1, 1, 0, 0, 0, TimeSpan.Zero));
        return password is null ? certificate.RawData : certificate.Export(X509ContentType.Pfx, password);
    }

    private static byte[] SignedData(params byte[][] certificates)
    {
        var writer = new AsnWriter(AsnEncodingRules.BER);
        var context = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (writer.PushSequence(context))
            using (writer.PushSequence())
            {
                writer.WriteInteger(1);
                using (writer.PushSetOf())
                {
                }

                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("1.2.840.113549.1.7.1");
                }

                using (writer.PushSetOf(context))
                {
                    foreach (var certificate in certificates)
                    {
                        writer.WriteEncodedValue(certificate);
                    }
                }

                using (writer.PushSetOf())
                {
                }
            }
        }

        return writer.Encode();
    }

    [Fact]
    public void Certificate_blob_has_the_thumbprint_and_the_certificate()
    {
        var der = Certificate();

        var operation = CertificateFiles.ToOperation(der, CertificateStoreKind.IntermediateAuthority);

        var thumbprint = Convert.ToHexString(SHA1.HashData(der));
        Assert.Equal(@"HKLM\SOFTWARE\Microsoft\SystemCertificates\CA\Certificates\" + thumbprint, operation.Key);
        Assert.Equal(("Blob", RegistryValueType.Binary), (operation.Name, operation.Type));
        var blob = Convert.FromHexString(operation.Data!);

        // Même structure que les magasins d'une image de Windows : 03000000 01000000 14000000, puis 20000000 01000000 et la longueur.
        Assert.Equal("030000000100000014000000" + thumbprint, Convert.ToHexString(blob, 0, 32));
        Assert.Equal("2000000001000000", Convert.ToHexString(blob, 32, 8));
        Assert.Equal(der.Length, BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(40)));
        Assert.Equal(der, blob[44..]);
    }

    [Fact]
    public void Certificates_are_read_from_der_pem_base64_and_pkcs7()
    {
        var first = Certificate();
        var second = Certificate("CN=Contoso Issuing");
        var pem = PemEncoding.WriteString("CERTIFICATE", first) + "\n" + PemEncoding.WriteString("CERTIFICATE", second) + "\n" + PemEncoding.WriteString("CERTIFICATE", first);

        Assert.Equal([first], CertificateFiles.Read(first));
        Assert.Equal([first, second], CertificateFiles.Read(Encoding.ASCII.GetBytes(pem)));
        Assert.Equal([first], CertificateFiles.Read(Encoding.ASCII.GetBytes(Convert.ToBase64String(first, Base64FormattingOptions.InsertLineBreaks))));
        Assert.Equal([first, second], CertificateFiles.Read(SignedData(first, second)));
        Assert.Equal([second], CertificateFiles.Read(Encoding.ASCII.GetBytes(PemEncoding.WriteString("PKCS7", SignedData(second)))));
        Assert.Throws<CryptographicException>(() => CertificateFiles.Read("bonjour"u8.ToArray()));
        Assert.Throws<CryptographicException>(() => CertificateFiles.Read(SignedData()));
        Assert.Throws<CryptographicException>(() => CertificateFiles.Read(SignedData(first)[..40]));
    }

    [Fact]
    public void Pfx_password_is_checked()
    {
        var pfx = Certificate(password: "secret");

        Assert.True(CertificateFiles.CanOpenPfx(pfx, "secret"));
        Assert.False(CertificateFiles.CanOpenPfx(pfx, "autre"));
        Assert.False(CertificateFiles.CanOpenPfx([1, 2, 3], null));
    }

    [Fact]
    public void Firewall_rule_uses_the_registry_grammar()
    {
        Assert.Equal(
            "v2.20|Action=Allow|Active=TRUE|Dir=In|Protocol=6|LPort=3389|Name=Bureau à distance|",
            FirewallRules.ToRegistryValue(new FirewallRuleAddition { Name = "Bureau à distance", LocalPorts = "3389" }));
        Assert.Equal(
            @"v2.20|Action=Block|Active=TRUE|Dir=Out|Protocol=17|Profile=Domain|Profile=Public|LPort2_10=5000-5010|RPort=53|RPort=853|RA4=192.168.0.0/255.255.0.0|RA4=10.0.0.1-10.0.0.9|RA4=LocalSubnet|RA6=LocalSubnet|RA42=IntErnet|RA62=IntErnet|RA6=fd00::/8|App=%ProgramFiles%\Contoso\app.exe|Svc=Contoso|Name=Test|",
            FirewallRules.ToRegistryValue(new FirewallRuleAddition
            {
                Name = " Test ",
                Direction = FirewallDirection.Outbound,
                Action = FirewallAction.Block,
                Protocol = FirewallProtocol.Udp,
                Profiles = FirewallProfiles.Domain | FirewallProfiles.Public,
                LocalPorts = "5000-5010",
                RemotePorts = "53, 853",
                RemoteAddresses = "192.168.0.0/16, 10.0.0.1-10.0.0.9, localsubnet, Internet, fd00::/8",
                Program = @"""%ProgramFiles%\Contoso\app.exe""",
                Service = "Contoso",
            }));
        Assert.StartsWith("v2.20|Action=Allow|Active=TRUE|Dir=In|Protocol=58|Name=", FirewallRules.ToRegistryValue(new FirewallRuleAddition { Name = "Ping", Protocol = FirewallProtocol.IcmpV6 }));

        var operation = FirewallRules.ToOperation(new FirewallRuleAddition { Name = "A", Protocol = FirewallProtocol.Any });
        Assert.Equal(operation.Name, FirewallRules.ToOperation(new FirewallRuleAddition { Name = "A", Protocol = FirewallProtocol.Any }).Name);
        Assert.Matches("^\\{[0-9A-F-]{36}\\}$", operation.Name);
        Assert.Equal("v2.20|Action=Allow|Active=TRUE|Dir=In|Name=A|", operation.Data);
    }

    [Theory]
    [InlineData("80", true)]
    [InlineData("80,443", true)]
    [InlineData("RPC, RPCEPMap", true)]
    [InlineData("65536", false)]
    [InlineData("20-10", false)]
    [InlineData("http", false)]
    [InlineData(",", false)]
    public void Ports_are_checked(string ports, bool valid) =>
        Assert.Equal(valid, FirewallRules.InvalidPort(new FirewallRuleAddition { Name = "A" }, ports, local: true) is null);

    [Theory]
    [InlineData("10.0.0.0/255.0.0.0", true)]
    [InlineData("10.0.0.0/255.0.255.0", false)]
    [InlineData("10.0.0.0/33", false)]
    [InlineData("10.0", false)]
    [InlineData("10.0.0.9-10.0.0.1", false)]
    [InlineData("fe80::1-fe80::9", true)]
    [InlineData("serveur", false)]
    public void Addresses_are_checked(string addresses, bool valid) => Assert.Equal(valid, FirewallRules.InvalidAddress(addresses) is null);

    [Fact]
    public void Shortcut_follows_the_shell_link_format()
    {
        var link = ShortcutFiles.BuildLink(new ShortcutAddition
        {
            Name = "Outil",
            Target = @"C:\Outils\Démo.exe",
            Arguments = "--test",
            WorkingDirectory = @"C:\Outils",
            Icon = @"%SystemRoot%\System32\shell32.dll,-13",
        });

        // En-tête de 76 octets, classe ShellLink, indicateurs, attributs, index d'icône et fenêtre normale.
        Assert.Equal("4C0000000114020000000000C000000000000046", Convert.ToHexString(link, 0, 20));
        Assert.Equal(0x1u | 0x10 | 0x20 | 0x40 | 0x80 | 0x200, BinaryPrimitives.ReadUInt32LittleEndian(link.AsSpan(20)));
        Assert.Equal(0x20, BinaryPrimitives.ReadInt32LittleEndian(link.AsSpan(24)));
        Assert.Equal((-13, 1), (BinaryPrimitives.ReadInt32LittleEndian(link.AsSpan(56)), BinaryPrimitives.ReadInt32LittleEndian(link.AsSpan(60))));

        // Liste d'identifiants : ordinateur, lecteur, dossier, fichier, fin.
        var size = BinaryPrimitives.ReadUInt16LittleEndian(link.AsSpan(76));
        var types = new List<byte>();
        var position = 78;
        while (BinaryPrimitives.ReadUInt16LittleEndian(link.AsSpan(position)) is var length && length != 0)
        {
            types.Add(link[position + 2]);
            var item = link.AsSpan(position, length);
            if (item[2] is 0x31 or 0x32)
            {
                var extension = BinaryPrimitives.ReadUInt16LittleEndian(item[^2..]);
                Assert.Equal(length - extension, BinaryPrimitives.ReadUInt16LittleEndian(item[extension..]));
                Assert.Equal(0xBEEF0004, BinaryPrimitives.ReadUInt32LittleEndian(item[(extension + 4)..]));
                Assert.Equal(item[2] == 0x31 ? "Outils\0" : "Démo.exe\0", Encoding.Unicode.GetString(item[(extension + 20)..^2]));
            }

            position += length;
        }

        Assert.Equal([0x1F, 0x2F, 0x31, 0x32], types);
        Assert.Equal(78 + size, position + 2);

        // Chaînes comptées en caractères, puis bloc de variables d'environnement et fin.
        position += 2;
        var strings = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var count = BinaryPrimitives.ReadUInt16LittleEndian(link.AsSpan(position));
            strings.Add(Encoding.Unicode.GetString(link, position + 2, count * 2));
            position += 2 + (count * 2);
        }

        Assert.Equal([@"C:\Outils", "--test", @"%SystemRoot%\System32\shell32.dll"], strings);
        Assert.Equal("14030000010000A0", Convert.ToHexString(link, position, 8));
        Assert.Equal(@"C:\Outils\Démo.exe", Encoding.Unicode.GetString(link, position + 268, 520).TrimEnd('\0'));
        Assert.Equal(position + 0x314 + 4, link.Length);
    }

    [Fact]
    public void Shortcut_to_a_share_or_an_unknown_variable_has_no_identifier_list()
    {
        foreach (var target in new[] { @"\\serveur\partage", @"%CONTOSO%\app.exe" })
        {
            var link = ShortcutFiles.BuildLink(new ShortcutAddition { Name = "A", Target = target });
            Assert.Equal(0x280u, BinaryPrimitives.ReadUInt32LittleEndian(link.AsSpan(20)));
            Assert.Equal(76 + 0x314 + 4, link.Length);
        }

        Assert.Equal(
            "[InternetShortcut]\r\nURL=https://intranet.contoso.com/\r\nIconFile=%SystemRoot%\\System32\\shell32.dll\r\nIconIndex=13\r\n",
            ShortcutFiles.BuildUrl(new ShortcutAddition { Target = "https://intranet.contoso.com/", Icon = @"%SystemRoot%\System32\shell32.dll,13" }));
        Assert.True(ShortcutFiles.IsUrl("ms-settings:display"));
        Assert.False(ShortcutFiles.IsUrl(@"C:\Outils"));
    }

    internal static byte[] Font(string tag, params string[] names)
    {
        // Polices minimales : répertoire de tables et table « name » (nom complet, Macintosh puis Windows).
        byte[] Name(string name)
        {
            var mac = Encoding.Latin1.GetBytes("Mac " + name);
            var windows = Encoding.BigEndianUnicode.GetBytes(name);
            var table = new List<byte>();
            void U16(int value) => table.AddRange([(byte)(value >> 8), (byte)value]);
            foreach (var value in new[] { 0, 3, 42, 1, 0, 0, 4, mac.Length, 0, 3, 1, 0x409, 2, 4, 0, 3, 1, 0x409, 4, windows.Length, mac.Length })
            {
                U16(value);
            }

            return [.. table, .. mac, .. windows];
        }

        var collection = names.Length > 1;
        var file = new List<byte>();
        if (collection)
        {
            file.AddRange("ttcf"u8.ToArray());
            file.AddRange([0, 1, 0, 0, 0, 0, 0, (byte)names.Length]);
            file.AddRange(new byte[4 * names.Length]);
        }

        for (var i = 0; i < names.Length; i++)
        {
            var table = Name(names[i]);
            var start = file.Count;
            if (collection)
            {
                file[12 + (4 * i) + 2] = (byte)(start >> 8);
                file[12 + (4 * i) + 3] = (byte)start;
            }

            file.AddRange(Encoding.Latin1.GetBytes(tag));
            file.AddRange([0, 1, 0, 0, 0, 0, 0, 0]);
            file.AddRange("name"u8.ToArray());
            file.AddRange(new byte[4]);
            var offset = new byte[8];
            BinaryPrimitives.WriteInt32BigEndian(offset, start + 28);
            BinaryPrimitives.WriteInt32BigEndian(offset.AsSpan(4), table.Length);
            file.AddRange(offset);
            file.AddRange(table);
        }

        return [.. file];
    }

    [Fact]
    public void Font_name_is_read_from_the_file()
    {
        Assert.Equal("Contoso Sans Bold (TrueType)", FontFiles.RegistryName(Font("\0\u0001\0\0", "Contoso Sans Bold")));
        Assert.Equal("Contoso Serif (OpenType)", FontFiles.RegistryName(Font("OTTO", "Contoso Serif")));
        Assert.Equal("Cambria & Cambria Math (TrueType)", FontFiles.RegistryName(Font("\0\u0001\0\0", "Cambria", "Cambria Math")));
        Assert.Null(FontFiles.RegistryName("MZ, pas une police"u8));
        Assert.Null(FontFiles.RegistryName(Font("OTTO", "Tronquée").AsSpan(0, 50)));
        Assert.Null(FontFiles.RegistryName([]));
    }

    [Fact]
    public void Policy_file_is_read_and_written_byte_for_byte()
    {
        // [Software\A;B;REG_DWORD;4;1] : exemple de la documentation du format.
        var expected = Convert.FromHexString("5052656701000000" + "5B00" + Hex(@"Software\A") + "0000" + "3B00" + "42000000" + "3B00" + "04000000" + "3B00" + "04000000" + "3B00" + "01000000" + "5D00");
        var record = Assert.Single(PolicyFile.Parse(expected));
        Assert.Equal((@"Software\A", "B", 4u), (record.Key, record.Value, record.Type));
        Assert.Equal([1, 0, 0, 0], record.Data);
        Assert.Equal(expected, PolicyFile.Write([record]));

        Assert.Throws<InvalidDataException>(() => PolicyFile.Parse([1, 2, 3]));
        Assert.Throws<InvalidDataException>(() => PolicyFile.Parse(expected[..^4]));
    }

    private static string Hex(string text) => Convert.ToHexString(Encoding.Unicode.GetBytes(text));

    private static PolicyRecord Text(string value, uint type, string data) => new(@"Software\Policies\Contoso", value, type, Encoding.Unicode.GetBytes(data + "\0"));

    [Fact]
    public void Policy_records_become_registry_operations()
    {
        var operations = PolicyFile.ToOperations(
            [
                Text("Texte", 1, "a"), Text("Chemin", 2, "%windir%"), Text("Liste", 7, "a\0b\0"), Text("**del.Ancien", 1, " "),
                Text("**DeleteValues", 1, "Un;Deux"), Text("**DeleteKeys", 1, "Sous"), Text("**delvals.", 1, " "), Text("**soft.Doux", 1, "x"),
                new(@"Software\Policies\Contoso", "Grand", 11, [2, 0, 0, 0, 0, 0, 0, 0]), new(@"Software\Policies\Contoso", "Brut", 3, [1, 0xFF]),
            ],
            GroupPolicyScope.User).ToList();

        Assert.All(operations, o => Assert.StartsWith(@"HKCU\Software\Policies\Contoso", o.Key));
        Assert.Equal(
            [
                "SetValue Texte String a", "SetValue Chemin ExpandString %windir%", "SetValue Liste MultiString a\nb", "DeleteValue Ancien", "DeleteValue Un", "DeleteValue Deux",
                "DeleteKey ", "SetValue Doux String x", "SetValue Grand QWord 2", "SetValue Brut Binary 01FF",
            ],
            operations.Select(o => o.Kind == RegistryOperationKind.SetValue ? $"{o.Kind} {o.Name} {o.Type} {o.Data}" : $"{o.Kind} {o.Name}"));
    }

    [Fact]
    public void Wifi_profiles_follow_the_windows_schema()
    {
        XNamespace ns = "http://www.microsoft.com/networking/WLAN/profile/v1";
        var profile = XDocument.Parse(WifiProfiles.BuildXml(new WifiProfileAddition { Ssid = "Café & Co", Hidden = true, AutoConnect = false }, "motdepasse")).Root!;

        Assert.Equal("Café & Co", profile.Element(ns + "name")!.Value);
        Assert.Equal("436166C3A9202620436F", profile.Descendants(ns + "hex").Single().Value);
        Assert.Equal(["true", "ESS", "manual", "WPA2PSK", "AES", "passPhrase", "motdepasse"], new[] { "nonBroadcast", "connectionType", "connectionMode", "authentication", "encryption", "keyType", "keyMaterial" }.Select(n => profile.Descendants(ns + n).Single().Value));

        var open = WifiProfiles.BuildXml(new WifiProfileAddition { Ssid = "Invités", Security = WifiSecurity.Open }, null);
        Assert.False(WifiProfiles.ContainsKey(open));
        Assert.Null(WifiProfiles.CheckXml(open));
        Assert.Contains("<authentication>WPA3SAE</authentication>", WifiProfiles.BuildXml(new WifiProfileAddition { Ssid = "A", Security = WifiSecurity.Wpa3Personal }, "motdepasse"));
        Assert.NotNull(WifiProfiles.CheckXml("<a>"));
        Assert.NotNull(WifiProfiles.CheckXml("<a/>"));
        Assert.True(WifiProfiles.IsKey(new string('a', 64), WifiSecurity.Wpa2Personal));
        Assert.False(WifiProfiles.IsKey(new string('a', 64), WifiSecurity.Wpa3Personal));
        Assert.False(WifiProfiles.IsKey("court", WifiSecurity.Wpa2Personal));
        Assert.False(WifiProfiles.IsKey("motdepassé", WifiSecurity.Wpa2Personal));
    }

    [Fact]
    public void Scheduled_tasks_follow_the_windows_schema()
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var task = new ScheduledTaskAddition { Name = @"\Contoso\Inventaire", Program = @"C:\Outils\inv.exe", Arguments = "/a & /b", Trigger = TaskTriggerKind.Weekly, Time = "07:30" };
        var text = ScheduledTasks.BuildXml(task);
        var root = XDocument.Parse(text).Root!;

        Assert.Null(ScheduledTasks.CheckXml(text));
        Assert.Equal("2024-01-01T07:30:00", root.Descendants(ns + "StartBoundary").Single().Value);
        Assert.Equal(DayOfWeek.Monday, new DateOnly(2024, 1, 1).DayOfWeek);
        Assert.Equal("S-1-5-18", root.Descendants(ns + "UserId").Single().Value);
        Assert.Equal((@"C:\Outils\inv.exe", "/a & /b"), (root.Descendants(ns + "Command").Single().Value, root.Descendants(ns + "Arguments").Single().Value));

        // Le schéma impose l'ordre des sections.
        Assert.Equal(["RegistrationInfo", "Triggers", "Principals", "Settings", "Actions"], root.Elements().Select(e => e.Name.LocalName));

        var logon = new ScheduledTaskAddition { Name = "A", Program = "a.exe", Trigger = TaskTriggerKind.Logon, RunAs = TaskPrincipalKind.InteractiveUser, HighestPrivileges = false };
        Assert.Contains("<GroupId>S-1-5-32-545</GroupId>", ScheduledTasks.BuildXml(logon));
        Assert.Contains("<LogonTrigger>", ScheduledTasks.BuildXml(logon));
        Assert.Equal((@"\Contoso\", "Inventaire"), ScheduledTasks.SplitName(@"Contoso/Inventaire"));
        Assert.Equal(("\\", "A"), ScheduledTasks.SplitName("A"));
        Assert.Null(ScheduledTasks.SplitName(@"\A\\B"));
        Assert.NotNull(ScheduledTasks.CheckXml("<Task/>"));
    }
}
