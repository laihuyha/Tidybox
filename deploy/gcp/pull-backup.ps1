# Copies the newest VM backup to this machine. A copy off the VM survives losing the VM or its disk.
# The archive holds the database and the unencrypted token keys: keep it in your user folder only.
param([string]$To = (Join-Path $env:USERPROFILE 'TidyboxVmBackups'))
. "$PSScriptRoot\common.ps1"

$latest = (& gcloud compute ssh $Instance "--zone=$Zone" '--command=sudo ls -1t /home/tidybox/backups/ | grep -m1 ^tidybox-') | Select-Object -Last 1
if ($LASTEXITCODE -ne 0 -or -not $latest) { throw 'No backup on the VM yet (the first one runs at 03:30 VM time, or: sudo systemctl start tidybox-backup).' }
$latest = $latest.Trim()

$tmp = "/tmp/$latest"
Invoke-OnVm "sudo install -m 600 -o `$(id -un) /home/tidybox/backups/$latest $tmp"
try {
    New-Item -ItemType Directory -Force $To | Out-Null
    Invoke-Gcloud compute scp "${Instance}:$tmp" $To "--zone=$Zone"
}
finally {
    Invoke-OnVm "rm -f $tmp"
}
Write-Host "Saved $(Join-Path $To $latest)"
