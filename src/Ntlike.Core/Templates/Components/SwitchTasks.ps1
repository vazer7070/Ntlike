# Désactive ou active ($enable) les tâches planifiées désignées par les motifs, dans tous les dossiers du planificateur.
$word = $(if ($enable) { 'activée' } else { 'désactivée' })
$set = New-NtlPatternSet -Patterns $patterns
$scheduler = New-Object -ComObject 'Schedule.Service'
$scheduler.Connect()
$folders = New-Object System.Collections.Queue
$folders.Enqueue($scheduler.GetFolder('\'))
$count = 0
while ($folders.Count -gt 0) {
    $folder = $folders.Dequeue()
    foreach ($child in @($folder.GetFolders(0))) {
        $folders.Enqueue($child)
    }
    foreach ($task in @($folder.GetTasks(1))) {
        $path = [string]$task.Path
        if ([bool]$task.Enabled -eq $enable -or $null -eq (Find-NtlPattern -Set $set -Names @($path, $path.TrimStart('\')))) {
            continue
        }
        try {
            $task.Enabled = $enable
            $count++
            Write-Output ('Tâche ' + $word + ' : ' + $path)
        }
        catch {
            Write-Output ('Tâche non ' + $word + ' : ' + $path + ' (' + $_.Exception.GetBaseException().Message + ')')
        }
    }
}
Write-Output ('Tâches ' + $word + 's : ' + $count + '.')
