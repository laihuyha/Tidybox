# Builds Tidybox for linux-x64, uploads it and runs setup.sh on the VM. Safe to run again (each run updates the app).
#   -WithClientSecret  also uploads %LOCALAPPDATA%\Tidybox\client_secret.json (first deploy, or after changing the OAuth client)
#   -SetupOnly         uploads only the scripts and service (no build), e.g. to change the service settings
param([switch]$WithClientSecret, [switch]$SetupOnly)
. "$PSScriptRoot\common.ps1"

$repo = (Resolve-Path "$PSScriptRoot\..\..").Path
$stage = Join-Path ([IO.Path]::GetTempPath()) 'tidybox-deploy'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null

# The VM runs bash: ship the scripts with LF endings whatever git checked out.
foreach ($file in 'setup.sh', 'backup.sh', 'tidybox.service') {
    $text = [IO.File]::ReadAllText((Join-Path $PSScriptRoot $file)) -replace "`r`n", "`n"
    [IO.File]::WriteAllText((Join-Path $stage $file), $text)
}

if (-not $SetupOnly) {
    $app = Join-Path $stage 'app'
    & dotnet publish "$repo\src\Tidybox" -c Release -r linux-x64 --self-contained -o $app
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
    # Built straight into the publish folder: the repo's wwwroot is never touched, so a running dotnet watch keeps going.
    Push-Location "$repo\src\Tidybox\ClientApp"
    try {
        if (-not (Test-Path node_modules)) { & npm ci; if ($LASTEXITCODE -ne 0) { throw 'npm ci failed' } }
        & npm run build -- --outDir (Join-Path $app 'wwwroot') --emptyOutDir
        if ($LASTEXITCODE -ne 0) { throw 'npm run build failed' }
    }
    finally { Pop-Location }
    & tar -czf (Join-Path $stage 'tidybox-app.tgz') -C $app .
    if ($LASTEXITCODE -ne 0) { throw 'tar failed' }
    Remove-Item $app -Recurse -Force
}

if ($WithClientSecret) {
    $secret = Join-Path $env:LOCALAPPDATA 'Tidybox\client_secret.json'
    if (-not (Test-Path $secret)) { throw "Not found: $secret" }
    Copy-Item $secret $stage
}

$upload = '/tmp/tidybox-upload'
Invoke-OnVm "rm -rf $upload && mkdir -m 700 $upload"
$files = Get-ChildItem $stage -File | ForEach-Object FullName
Invoke-Gcloud compute scp @files "${Instance}:$upload/" "--zone=$Zone"
Invoke-OnVm "sudo bash $upload/setup.sh $upload"
Remove-Item $stage -Recurse -Force
Write-Host "Deployed. Open the app with deploy/gcp/tunnel.ps1"
