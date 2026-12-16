# Shared by the deploy scripts: dot-source it. Override the VM with $env:TIDYBOX_VM / $env:TIDYBOX_ZONE.
$ErrorActionPreference = 'Stop'
$Instance = if ($env:TIDYBOX_VM) { $env:TIDYBOX_VM } else { 'tidybox' }
# us-west1, us-central1 and us-east1 are the Always Free regions for e2-micro.
$Zone = if ($env:TIDYBOX_ZONE) { $env:TIDYBOX_ZONE } else { 'us-central1-a' }
$AppPort = 5178

if (-not (Get-Command gcloud -ErrorAction SilentlyContinue)) {
    throw 'gcloud is not installed. See docs/trien-khai-gcp.md, step 1.'
}

function Invoke-Gcloud {
    & gcloud @args
    if ($LASTEXITCODE -ne 0) { throw "gcloud $($args -join ' ') failed with exit code $LASTEXITCODE" }
}

function Invoke-OnVm([string]$Command) {
    Invoke-Gcloud compute ssh $Instance "--zone=$Zone" "--command=$Command"
}
