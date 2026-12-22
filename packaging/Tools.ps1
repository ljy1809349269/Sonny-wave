# Build features use only a workspace-local toolchain, or a developer's
# already installed .NET 10 SDK. Never add a directory to the user's PATH.
function Get-SonnyDotnet {
    $local = Join-Path $PSScriptRoot '..\.tools\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $local) { return (Resolve-Path -LiteralPath $local).Path }
    $installed = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if ($installed -and (& $installed.Source --version) -like '10.*') { return $installed.Source }
    throw 'Install .NET 10 SDK or prepare the workspace toolchain first.'
}

# A named candidate has separate publish and RID output paths. Use a
# process-local suffix when a previous test still verifies its original files.
function Get-SonnyCandidateFolder {
    $suffix = $env:SONNYWAVE_VERIFY_SLOT
    if (!$suffix) { return 'candidate' }
    if ($suffix -cnotmatch '\A[a-z0-9]{1,16}\z') { throw 'Invalid isolated build name.' }
    return "candidate-$suffix"
}

function Test-SonnyExecutable([string] $Path) {
    $prior = $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR
    try {
        $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\.check\bundles'))
        $probe = Start-Process -FilePath $Path -ArgumentList '--self-check' -PassThru -WindowStyle Hidden
        try {
            if (-not $probe.WaitForExit(60000)) { throw 'Packaged self-check timed out.' }
            if ($probe.ExitCode -ne 0) { throw "Packaged self-check failed at stage $($probe.ExitCode)" }
        } finally { $probe.Dispose() }
    } finally { $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = $prior }
}

function Import-SonnyVersionSlot {
    if (-not ('SonnyWave.Distribution.VersionSlot' -as [type])) {
        Add-Type -Path (Join-Path $PSScriptRoot 'VersionSlot.cs')
    }
}

function Get-SonnyHash([string] $Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256 -ErrorAction Stop).Hash
}
