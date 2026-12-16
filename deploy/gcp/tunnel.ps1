# Opens http://127.0.0.1:5178 on this machine to the Tidybox on the VM, while this window stays open (Ctrl+C closes it).
# The port must stay 5178: Google sends the sign-in back to http://127.0.0.1:5178/oauth/callback.
. "$PSScriptRoot\common.ps1"

$busy = Get-NetTCPConnection -LocalPort $AppPort -State Listen -ErrorAction SilentlyContinue
if ($busy) {
    throw "Port $AppPort is already in use on this machine (a local Tidybox?). Stop it first: two Tidybox apps must never sync the same accounts."
}

Write-Host "Tunnel open: http://127.0.0.1:$AppPort  (Ctrl+C to close)"
& gcloud compute ssh $Instance "--zone=$Zone" -- -N -L "${AppPort}:localhost:${AppPort}"
