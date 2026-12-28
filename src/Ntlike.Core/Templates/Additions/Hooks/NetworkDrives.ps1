$null = Register-ScheduledTask -TaskPath '\NTLike\' -TaskName 'NetworkDrives' -Xml $ntlTask -Force -ErrorAction Stop
Write-NtlikeLog -Message 'Lecteurs réseau : tâche de connexion créée.'
