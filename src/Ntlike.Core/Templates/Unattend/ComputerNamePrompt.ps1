# Passe specialize : demande le nom de l'ordinateur et le garde pour le premier démarrage. Le script reste sur le poste : un poste
# copié d'une machine de référence demande son propre nom.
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
    $text = ''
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

$ntlClone = ''
try {
    # Date de la préparation de Windows (sysprep) : un redémarrage au milieu de la passe ne repose pas la question, une copie si.
    $ntlClone = ([string](Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\Setup' -Name CloneTag -ErrorAction SilentlyContinue).CloneTag).Trim()
    $ntlKept = @{}
    if (Test-Path -LiteralPath $ntlAnswer -PathType Leaf) {
        foreach ($ntlLine in [System.IO.File]::ReadAllLines($ntlAnswer)) { if ($ntlLine -match '^(\w+)=(.*)$') { $ntlKept[$Matches[1]] = $Matches[2] } }
    }
    if ($ntlKept['name'] -and ($ntlKept['clone'] -eq $ntlClone)) {
        Write-NtlikeLog -Message ('Nom déjà saisi : {0}.' -f $ntlKept['name'])
    }
    else {
        try { $ntlName = Read-NtlName 'Show-NtlWindow' }
        catch {
            Write-NtlikeLog -Message ('Fenêtre impossible : ' + $_.Exception.Message) -Level Warning
            $ntlName = Read-NtlName 'Read-NtlConsole'
        }
        Save-NtlAnswer 'name' $ntlName
        Write-NtlikeLog -Message ('Nom saisi : {0}.' -f $ntlName)
    }
}
catch {
    Write-NtlikeLog -Message ('Nom de l''ordinateur non demandé : ' + $_.Exception.Message) -Level Error
    try { Save-NtlAnswer 'error' ($_.Exception.Message -replace '\s+', ' ') } catch { }
}

# Certains codes de sortie feraient redémarrer ou arrêter l'installation.
exit 0
