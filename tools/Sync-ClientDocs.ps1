# Compare tracked copies only. Use -Apply after reviewing both working trees.
[CmdletBinding(SupportsShouldProcess)]
param(
    [string[]]$ClientRoot,
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$source = Join-Path $repo 'docs'
if (-not $ClientRoot) {
    $parent = Split-Path -Parent $repo
    $ClientRoot = @((Join-Path $parent 'FurpaMerkezArayuzAngular'), (Join-Path $parent 'FurpaMerkezTerminal'))
}

function Get-DocText([string]$Path) {
    return [IO.File]::ReadAllText($Path).Replace("`r`n", "`n")
}

$pending = @()
foreach ($client in $ClientRoot) {
    $root = (Resolve-Path -LiteralPath $client).ProviderPath
    $paths = git -C $root ls-files -- '*.md' 'API_SOZLESMESI.json'
    if ($LASTEXITCODE) { throw "Cannot list documents in $root" }
    $count = 0
    foreach ($path in $paths) {
        if ($path -notmatch '^(docs/)?[^/]+$' -or $path -match '(^|/)README\.md$') { continue }
        $from = Join-Path $source (Split-Path -Leaf $path)
        if (-not (Test-Path -LiteralPath $from -PathType Leaf)) { continue }
        $count++
        $to = Join-Path $root $path
        if ((Test-Path -LiteralPath $to -PathType Leaf) -and (Get-DocText $from) -ceq (Get-DocText $to)) { continue }
        $state = git -C $root status --porcelain -- $path
        if ($LASTEXITCODE) { throw "Cannot check $to" }
        if ($Apply -and $state) { throw "Local edit, merge into API docs first: $to" }
        $pending += [pscustomobject]@{ Source = $from; Target = $to }
    }
    if (!$count) { throw "No shared documentation in $root" }
    Write-Output "$root - $count shared documents"
}

foreach ($item in $pending) {
    if (-not $Apply) { Write-Output "Different: $($item.Target)" }
    elseif ($PSCmdlet.ShouldProcess($item.Target, 'Copy API documentation')) {
        Copy-Item -LiteralPath $item.Source -Destination $item.Target
        if ((Get-DocText $item.Target) -cne (Get-DocText $item.Source)) { throw "Copy failed: $($item.Target)" }
        Write-Output "Updated: $($item.Target)"
    }
}
if (-not $pending) { Write-Output 'All shared documents match.' }
