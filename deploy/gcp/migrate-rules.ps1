# Moves your rules and services from the Windows Tidybox to the VM, through the app's own API (the .db file is never opened).
#   1. Local Tidybox running:          .\migrate-rules.ps1 -Export
#   2. Stop it, open tunnel.ps1, connect the same Gmail accounts on the VM, then:  .\migrate-rules.ps1 -Import
# Export only reads. Import is safe to run again: a service or rule already there (same domain / same name) is skipped.
# Rules limited to some accounts are matched to the VM's accounts by email; one whose account is not connected yet is skipped.
param(
    [switch]$Export,
    [switch]$Import,
    [string]$File = (Join-Path $env:USERPROFILE 'tidybox-rules.json'),
    [string]$BaseUrl = 'http://127.0.0.1:5178'
)
$ErrorActionPreference = 'Stop'
if ($Export -eq $Import) { throw 'Pass exactly one of -Export or -Import.' }

# The parentheses make a JSON array come out one item at a time (Invoke-RestMethod emits it as a single object).
function Get-Api([string]$Path) { (Invoke-RestMethod -Uri "$BaseUrl$Path" -Method Get) | ForEach-Object { $_ } }
function Send-Api([string]$Path, $Body) {
    Invoke-RestMethod -Uri "$BaseUrl$Path" -Method Post -Headers @{ Origin = $BaseUrl } `
        -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 5)))
}

if ($Export) {
    $dump = [ordered]@{
        accounts = @(Get-Api '/api/accounts' | ForEach-Object { [ordered]@{ id = $_.id; email = $_.email } })
        services = @(Get-Api '/api/services' | ForEach-Object { [ordered]@{ domain = $_.domain; name = $_.name; isBank = $_.isBank } })
        rules    = @(Get-Api '/api/rules')
    }
    [IO.File]::WriteAllText($File, ($dump | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
    Write-Host "Exported $($dump.rules.Count) rules and $($dump.services.Count) services to $File"
    return
}

$dump = [IO.File]::ReadAllText($File, [Text.Encoding]::UTF8) | ConvertFrom-Json
$emailOf = @{}; foreach ($a in $dump.accounts) { $emailOf[$a.id] = $a.email }
$idOf = @{}; foreach ($a in Get-Api '/api/accounts') { $idOf[$a.email.ToLowerInvariant()] = $a.id }

$haveDomains = @(Get-Api '/api/services' | ForEach-Object { $_.domain.ToLowerInvariant() })
$services = 0
foreach ($s in $dump.services) {
    if ($haveDomains -contains $s.domain.ToLowerInvariant()) { continue }
    Send-Api '/api/services' @{ domain = $s.domain; name = $s.name; isBank = [bool]$s.isBank } | Out-Null
    $services++
}

$haveNames = @(Get-Api '/api/rules' | ForEach-Object name)
$rules = 0; $skipped = @()
foreach ($r in $dump.rules) {
    if ($haveNames -contains $r.name) { continue }
    $wanted = @($r.accountIds)
    $accounts = @($wanted | ForEach-Object { $email = $emailOf[$_]; if ($email) { $idOf[$email.ToLowerInvariant()] } } | Where-Object { $_ })
    if ($accounts.Count -ne $wanted.Count) {
        $skipped += $r.name
        continue
    }
    Send-Api '/api/rules' ([ordered]@{
        name = $r.name; enabled = [bool]$r.enabled; accountIds = $accounts; combinator = $r.combinator
        fromPattern = $r.fromPattern; domainPattern = $r.domainPattern; subjectContains = $r.subjectContains
        subjectRegex = $r.subjectRegex; listIdPattern = $r.listIdPattern; hasUnsubscribe = $r.hasUnsubscribe
        category = $r.category; markRead = [bool]$r.markRead; markImportant = [bool]$r.markImportant; noAi = [bool]$r.noAi
    }) | Out-Null
    $rules++
}

# Same order as on Windows; rules that exist only on the VM stay after them.
$target = @(Get-Api '/api/rules')
$order = @($dump.rules | ForEach-Object { $name = $_.name; $target | Where-Object name -eq $name | Select-Object -First 1 -ExpandProperty id })
$order = @($order | Select-Object -Unique)
$order += @($target | Where-Object { $order -notcontains $_.id } | ForEach-Object id)
Send-Api '/api/rules/order' @{ ids = $order } | Out-Null

Write-Host "Imported $rules rules and $services services; order matched."
if ($skipped) { Write-Host "Skipped (account not connected on the VM yet, run again after connecting it): $($skipped -join ', ')" }
