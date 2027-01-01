# Passe specialize : demande le nom de l'ordinateur, l'écrit dans le fichier de réponses que Windows est en train de lire et le garde
# pour le premier démarrage, qui renomme l'ordinateur si Windows n'en a pas tenu compte. Le script reste sur le poste : un poste copié
# d'une machine de référence demande son propre nom.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$ntlTitle = 'Nom de l''ordinateur'
$ntlAnswer = Join-Path $env:SystemRoot 'Setup\NTLike\State\ComputerName.txt'

function Write-NtlikeLog {
    param([string]$Message, [string]$Level = 'Info')
    try {
        $ntlDirectory = [Environment]::ExpandEnvironmentVariables($NtlLogDirectory)
        if (-not (Test-Path -LiteralPath $ntlDirectory)) { $null = New-Item -ItemType Directory -Path $ntlDirectory -Force }
        $ntlLine = '{0} [{1}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Level.ToUpperInvariant(), $Message
        Add-Content -LiteralPath (Join-Path $ntlDirectory 'ComputerName.log') -Value $ntlLine -Encoding UTF8
    }
    catch { }
}

function Show-NtlWindow([string]$Text, [string]$Reason) {
    # Texte saisi ; rien si la fenêtre est fermée.
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing
    [System.Windows.Forms.Application]::EnableVisualStyles()
    $form = New-Object System.Windows.Forms.Form
    try {
        $form.Text = $ntlTitle
        $form.Font = New-Object System.Drawing.Font('Segoe UI', 11)
        $form.ClientSize = New-Object System.Drawing.Size(500, 136)
        $form.FormBorderStyle = 'FixedDialog'
        $form.StartPosition = 'CenterScreen'
        $form.MaximizeBox = $false
        $form.MinimizeBox = $false
        $form.TopMost = $true

        $box = New-Object System.Windows.Forms.TextBox
        $box.SetBounds(20, 20, 460, 28)
        $box.AccessibleName = $ntlTitle
        $box.Text = $Text
        $form.Controls.Add($box)

        $message = New-Object System.Windows.Forms.Label
        $message.SetBounds(18, 54, 462, 24)
        $message.ForeColor = [System.Drawing.Color]::Firebrick
        $message.Text = $Reason
        $form.Controls.Add($message)

        $ok = New-Object System.Windows.Forms.Button
        $ok.SetBounds(390, 88, 90, 32)
        $ok.Text = 'OK'
        $ok.DialogResult = 'OK'
        $form.Controls.Add($ok)
        $form.AcceptButton = $ok

        # Les écrans de l'installation reprennent parfois le clavier pendant qu'ils s'affichent.
        $timer = New-Object System.Windows.Forms.Timer
        $timer.Interval = 1000
        $timer.Tag = 0
        $timer.Add_Tick({
            $timer.Tag = $timer.Tag + 1
            if ($timer.Tag -ge 30) { $timer.Stop() }
            if (-not $form.ContainsFocus) { $form.Activate() }
        })
        $form.Add_Shown({ $form.Activate(); $null = $box.Focus(); $box.SelectAll(); $timer.Start() })
        $result = $form.ShowDialog()
        $timer.Dispose()
        if ($result -ne 'OK') { return }
        return $box.Text
    }
    finally { $form.Dispose() }
}

function Read-NtlConsole([string]$Text, [string]$Reason) {
    if ([Console]::IsInputRedirected) { throw 'console sans clavier' }
    if ($Reason) { Write-Host $Reason }
    $question = $ntlTitle
    if ($Text) { $question += ' [' + $Text + ']' }
    $typed = Read-Host -Prompt $question
    if (-not $typed) { return $Text }
    return $typed
}

function Read-NtlName([string]$Ask) {
    # La question revient jusqu'à un nom qui convient ; une fenêtre qui se ferme toute seule n'arrête pas l'installation.
    $text = $ntlProposal
    $reason = ''
    $closed = 0
    while ($true) {
        $typed = & $Ask $text $reason
        if ($null -eq $typed) {
            $closed++
            if ($closed -ge 100) { throw 'question toujours fermée sans réponse' }
            continue
        }
        $text = ([string]$typed).Trim()
        $reason = [string](Get-NtlNameProblem $text)
        if (-not $reason) { return $text }
        Write-NtlikeLog -Message ('Nom refusé : {0} ({1}).' -f $text, $reason)
        $reason = $reason.Substring(0, 1).ToUpperInvariant() + $reason.Substring(1)
    }
}

function Save-NtlAnswer([string]$Key, [string]$Value) {
    $folder = Split-Path -Path $ntlAnswer -Parent
    if (-not (Test-Path -LiteralPath $folder)) { $null = New-Item -ItemType Directory -Path $folder -Force }
    [System.IO.File]::WriteAllLines($ntlAnswer, [string[]]@(($Key + '=' + $Value), ('clone=' + $ntlClone)))
}

function Set-NtlAnswerFile([string]$Path, [string]$Name) {
    # Nom de la passe specialize ; le reste du fichier et son encodage ne changent pas. Faux si le fichier ne donne aucun nom.
    $document = New-Object System.Xml.XmlDocument
    $document.PreserveWhitespace = $true
    $document.Load($Path)
    $names = New-Object System.Xml.XmlNamespaceManager($document.NameTable)
    $names.AddNamespace('u', 'urn:schemas-microsoft-com:unattend')
    $nodes = @($document.SelectNodes('/u:unattend/u:settings[@pass="specialize"]/u:component[@name="Microsoft-Windows-Shell-Setup"]/u:ComputerName', $names))
    if ($nodes.Count -eq 0) { return $false }
    foreach ($node in $nodes) { $node.InnerText = $Name }
    $start = [System.IO.File]::ReadAllBytes($Path)
    $settings = New-Object System.Xml.XmlWriterSettings
    $settings.NewLineChars = "`r`n"
    if (($start[0] -eq 0xFF) -and ($start[1] -eq 0xFE)) { $settings.Encoding = [System.Text.Encoding]::Unicode }
    elseif (($start[0] -eq 0xFE) -and ($start[1] -eq 0xFF)) { $settings.Encoding = [System.Text.Encoding]::BigEndianUnicode }
    else { $settings.Encoding = New-Object System.Text.UTF8Encoding(($start[0] -eq 0xEF)) }
    $stream = New-Object System.IO.MemoryStream
    $writer = [System.Xml.XmlWriter]::Create($stream, $settings)
    $document.Save($writer)
    $writer.Close()
    # Copié d'un support, le fichier peut être en lecture seule.
    [System.IO.File]::SetAttributes($Path, 'Normal')
    [System.IO.File]::WriteAllBytes($Path, $stream.ToArray())
    return $true
}

function Set-NtlAnswerFiles([string]$Name) {
    # Fichier désigné par le registre, puis endroits où Windows cherche ses réponses une fois installé (documentation de Microsoft).
    $places = @([Environment]::ExpandEnvironmentVariables([string](Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\Setup' -Name UnattendFile -ErrorAction SilentlyContinue).UnattendFile))
    foreach ($relative in @('Panther\unattend.xml', 'Panther\Unattend\unattend.xml', 'Panther\Unattend\autounattend.xml', 'System32\Sysprep\unattend.xml')) { $places += Join-Path $env:SystemRoot $relative }
    $written = @()
    foreach ($place in $places) {
        # Un support d'installation reste tel quel.
        if ((-not $place) -or ($written -contains $place) -or (-not $place.StartsWith($env:SystemRoot, [System.StringComparison]::OrdinalIgnoreCase))) { continue }
        if (-not (Test-Path -LiteralPath $place -PathType Leaf)) { continue }
        try { if (Set-NtlAnswerFile $place $Name) { $written += $place } }
        catch { Write-NtlikeLog -Message ('{0} : {1}' -f $place, $_.Exception.Message) -Level Warning }
    }
    if ($written.Count -gt 0) { Write-NtlikeLog -Message ('Nom écrit dans {0}.' -f ($written -join ', ')) }
    else { Write-NtlikeLog -Message 'Aucun fichier de réponses ne reçoit le nom : le premier démarrage le donnera.' }
}

$ntlClone = ''
try {
    # Date de la préparation de Windows (sysprep) : un redémarrage au milieu de la passe ne repose pas la question, une copie si.
    $ntlClone = ([string](Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\Setup' -Name CloneTag -ErrorAction SilentlyContinue).CloneTag).Trim()
    $ntlKept = @{}
    if (Test-Path -LiteralPath $ntlAnswer -PathType Leaf) {
        foreach ($ntlLine in [System.IO.File]::ReadAllLines($ntlAnswer)) { if ($ntlLine -match '^(\w+)=(.*)$') { $ntlKept[$Matches[1]] = $Matches[2] } }
    }
    if ($ntlKept['name'] -and ($ntlKept['clone'] -eq $ntlClone)) {
        $ntlName = $ntlKept['name']
        Write-NtlikeLog -Message ('Nom déjà saisi : {0}.' -f $ntlName)
    }
    else {
        $ntlProposal = ''
        try { $ntlProposal = [string](Get-NtlProposal) }
        catch { Write-NtlikeLog -Message ('Nom proposé : ' + $_.Exception.Message) -Level Warning }
        try { $ntlName = Read-NtlName 'Show-NtlWindow' }
        catch {
            Write-NtlikeLog -Message ('Fenêtre impossible : ' + $_.Exception.Message) -Level Warning
            $ntlName = Read-NtlName 'Read-NtlConsole'
        }
        Save-NtlAnswer 'name' $ntlName
        Write-NtlikeLog -Message ('Nom saisi : {0}.' -f $ntlName)
    }
    try { Set-NtlAnswerFiles $ntlName }
    catch { Write-NtlikeLog -Message ('Fichier de réponses : ' + $_.Exception.Message) -Level Warning }
}
catch {
    Write-NtlikeLog -Message ('Nom de l''ordinateur non demandé : ' + $_.Exception.Message) -Level Error
    try { Save-NtlAnswer 'error' ($_.Exception.Message -replace '\s+', ' ') } catch { }
}

# Certains codes de sortie feraient redémarrer ou arrêter l'installation.
exit 0
