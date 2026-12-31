function New-NtlikeFogCertificateCheck {
    # Contrôle du serveur FOG d'après son autorité, pour les seules requêtes qui le reçoivent : rien n'entre dans le magasin de
    # certificats de Windows. Un bloc de script ne peut pas servir de rappel ici (il s'exécuterait hors du fil de PowerShell).
    param(
        [Parameter(Mandatory = $true)][string]$Server,
        [string]$Fingerprint,
        [string]$CertificateFile,
        [switch]$AcceptAny
    )
    $Fingerprint = $Fingerprint -replace '^sha256:' -replace '[^0-9a-f]'
    if ($null -eq ('Ntlike.FogCertificateCheck' -as [type])) {
        Add-Type -IgnoreWarnings -WarningAction SilentlyContinue -TypeDefinition '
using System;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Ntlike
{
    public sealed class FogCertificateCheck
    {
        private readonly X509Certificate2 root;
        private readonly string host;

        /// <summary>Sans autorité, tout certificat est accepté.</summary>
        public FogCertificateCheck(byte[] authority, string host)
        {
            this.root = authority == null ? null : new X509Certificate2(authority);
            this.host = host;
        }

        public RemoteCertificateValidationCallback Callback
        {
            get { return Validate; }
        }

        public static string Fingerprint(byte[] certificate)
        {
            using (SHA256 hash = SHA256.Create())
            {
                return BitConverter.ToString(hash.ComputeHash(new X509Certificate2(certificate).RawData)).Replace("-", string.Empty);
            }
        }

        private bool Validate(object sender, X509Certificate certificate, X509Chain presented, SslPolicyErrors errors)
        {
            if (errors == SslPolicyErrors.None || root == null)
            {
                return true;
            }

            if (certificate == null || errors != SslPolicyErrors.RemoteCertificateChainErrors)
            {
                return false;
            }

            // Windows peut taire un nom différent quand la chaîne est incomplète.
            X509Certificate2 leaf = new X509Certificate2(certificate);
            if (!HasName(leaf))
            {
                return false;
            }

            X509Chain chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.ExtraStore.Add(root);
            if (presented != null)
            {
                chain.ChainPolicy.ExtraStore.AddRange(presented.ChainPolicy.ExtraStore);
                foreach (X509ChainElement element in presented.ChainElements)
                {
                    chain.ChainPolicy.ExtraStore.Add(element.Certificate);
                }
            }

            // Seul défaut admis : une racine inconnue de Windows, si elle est celle attendue.
            chain.Build(leaf);
            foreach (X509ChainStatus status in chain.ChainStatus)
            {
                if ((status.Status & ~X509ChainStatusFlags.UntrustedRoot) != 0)
                {
                    return false;
                }
            }

            int count = chain.ChainElements.Count;
            return count > 0 && Same(chain.ChainElements[count - 1].Certificate.RawData, root.RawData);
        }

        private bool HasName(X509Certificate2 leaf)
        {
            System.Net.IPAddress address;
            byte[] ip = System.Net.IPAddress.TryParse(host, out address) ? address.GetAddressBytes() : null;
            X509Extension names = leaf.Extensions["2.5.29.17"];
            if (names == null)
            {
                return ip == null && Matches(leaf.GetNameInfo(X509NameType.SimpleName, false));
            }

            // SEQUENCE de noms : [2] nom DNS, [7] adresse IP.
            byte[] data = names.RawData;
            int position = 1;
            ReadLength(data, ref position);
            while (position < data.Length)
            {
                int tag = data[position++];
                int length = ReadLength(data, ref position);
                if (length < 0 || length > data.Length - position)
                {
                    return false;
                }

                byte[] value = new byte[length];
                Array.Copy(data, position, value, 0, length);
                position += length;
                if (tag == 0x87 ? ip != null && Same(value, ip) : tag == 0x82 && ip == null && Matches(Encoding.ASCII.GetString(value)))
                {
                    return true;
                }
            }

            return false;
        }

        private static int ReadLength(byte[] data, ref int position)
        {
            if (position >= data.Length)
            {
                return -1;
            }

            int length = data[position++];
            if (length < 0x80)
            {
                return length;
            }

            int count = length & 0x7F;
            if (count == 0 || count > 3 || count > data.Length - position)
            {
                return -1;
            }

            length = 0;
            while (count-- > 0)
            {
                length = (length << 8) | data[position++];
            }

            return length;
        }

        private bool Matches(string name)
        {
            if (string.Equals(name, host, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            int dot = host.IndexOf(".", StringComparison.Ordinal);
            return dot > 0 && name != null && name.StartsWith("*.", StringComparison.Ordinal)
                && string.Equals(name.Substring(1), host.Substring(dot), StringComparison.OrdinalIgnoreCase);
        }

        private static bool Same(byte[] left, byte[] right)
        {
            return Convert.ToBase64String(left) == Convert.ToBase64String(right);
        }
    }
}'
    }

    # IdnHost n'existe qu'à partir de .NET Framework 4.6.
    $hostName = ([Uri]$Server).IdnHost
    if (-not $hostName) { $hostName = ([Uri]$Server).DnsSafeHost }
    if ($AcceptAny) { return (New-Object Ntlike.FogCertificateCheck($null, $hostName)) }
    $authority = $null
    if ($CertificateFile -and (Test-Path -LiteralPath $CertificateFile -PathType Leaf)) {
        $authority = [IO.File]::ReadAllBytes($CertificateFile)
        if ($Fingerprint -and [Ntlike.FogCertificateCheck]::Fingerprint($authority) -ne $Fingerprint) { $authority = $null }
    }
    if ($null -eq $authority) {
        if (-not $Fingerprint) { throw 'Certificat de l''autorité de FOG introuvable.' }

        # L'autorité publiée ne vaut que par son empreinte. Connexion à part : elle ne doit pas resservir aux requêtes suivantes.
        $address = $Server.TrimEnd('/') + '/management/other/ca.cert.der'
        $response = (New-NtlikeFogRequest -Uri $address -Check (New-Object Ntlike.FogCertificateCheck($null, $hostName)) -Separate).GetResponse()
        try {
            $buffer = New-Object IO.MemoryStream
            $response.GetResponseStream().CopyTo($buffer)
            $authority = $buffer.ToArray()
        }
        finally { $response.Close() }
        if ([Ntlike.FogCertificateCheck]::Fingerprint($authority) -ne $Fingerprint) {
            throw ('L''autorité publiée par {0} n''a pas l''empreinte attendue.' -f $Server)
        }
    }
    return (New-Object Ntlike.FogCertificateCheck($authority, $hostName))
}

function New-NtlikeFogRequest {
    param(
        [Parameter(Mandatory = $true)][string]$Uri,
        [object]$Check = $null,
        [switch]$Separate
    )
    $request = [Net.WebRequest]::Create($Uri)
    if ($null -ne $Check) { $request.ServerCertificateValidationCallback = $Check.Callback }
    if ($Separate) {
        $request.KeepAlive = $false
        $request.ConnectionGroupName = 'ntlike-ca'
    }
    return $request
}
