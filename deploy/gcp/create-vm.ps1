# Creates the Tidybox VM once (e2-micro, Debian 12, 30 GB standard disk: the Always Free shape).
# Safe to run again: an existing VM is left as it is. Opens no port: the app is reached through an SSH tunnel only.
. "$PSScriptRoot\common.ps1"

$project = (& gcloud config get-value project 2>$null)
if (-not $project) { throw 'No gcloud project selected. Run: gcloud config set project <PROJECT_ID>' }

Invoke-Gcloud services enable compute.googleapis.com

$existing = & gcloud compute instances list "--filter=name=$Instance" "--zones=$Zone" '--format=value(name)'
if ($existing) {
    Write-Host "VM $Instance already exists in $Zone (project $project); nothing created."
    return
}

Invoke-Gcloud compute instances create $Instance "--zone=$Zone" `
    --machine-type=e2-micro `
    --image-family=debian-12 --image-project=debian-cloud `
    --boot-disk-size=30GB --boot-disk-type=pd-standard `
    --labels=app=tidybox
Write-Host "VM $Instance created in $Zone. Next: deploy/gcp/deploy.ps1 -WithClientSecret"
