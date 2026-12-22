[CmdletBinding(DefaultParameterSetName='Build')]
param(
    [Parameter(ParameterSetName='Build')][switch] $VerifyOnly,
    [Parameter(ParameterSetName='Build')][Parameter(ParameterSetName='AfterExit')][switch] $Candidate,
    [Parameter(Mandatory,ParameterSetName='AfterExit')][ValidatePattern('^[A-Fa-f0-9]{64}$')][string] $VerifiedHash,
    [Parameter(Mandatory,ParameterSetName='AfterExit')][ValidatePattern('^[A-Fa-f0-9]{64}$')][string] $PreviousHash,
    [Parameter(Mandatory,ParameterSetName='Rollback')][switch] $Rollback,
    [string] $DesktopDirectory = [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'packaging\Tools.ps1')
Push-Location -LiteralPath $PSScriptRoot
try {
    $target = Join-Path $PSScriptRoot 'Sonny wave.exe'
    $afterExit = $PSCmdlet.ParameterSetName -eq 'AfterExit'
    if ($Candidate -and -not ($VerifyOnly -or $afterExit)) { throw 'Use -Candidate with -VerifyOnly or both verified hashes.' }
    $outputFlags = @()
    $out = Join-Path $PSScriptRoot 'src\bin\standalone'
    if ($Candidate) {
        # Isolate both the published EXE and its matching RID-specific DLLs
        # while another build is still undergoing endurance tests.
        $slot = Get-SonnyCandidateFolder
        $out = Join-Path $PSScriptRoot "src\bin\$slot\standalone"
        $outputFlags = @("-p:BaseOutputPath=bin/$slot/")
    }
    $payload = Join-Path $out 'Sonny wave.exe'
    $active = if (Test-Path -LiteralPath $target) { Get-SonnyHash $target } else { '' }
    if (-not $VerifyOnly) { Import-SonnyVersionSlot }
    if (-not $VerifyOnly -and -not $afterExit -and [SonnyWave.Distribution.VersionSlot]::Active($PSScriptRoot)) {
        throw 'Exit Sonny wave from the tray before replacing it.'
    }
    if ($afterExit) {
        $expected = $VerifiedHash.ToUpperInvariant()
        if ($active -ne $PreviousHash -or (Get-SonnyHash $payload) -ne $expected) {
            throw 'Release changed before handoff.'
        }
    } elseif ($Rollback) {
        $expected = [SonnyWave.Distribution.VersionSlot]::Previous($PSScriptRoot, $active)
        if (-not $expected) { throw 'There is no verified local version to restore.' }
        $payload = Join-Path $PSScriptRoot '.rollback\previous.bin'
    } else {
        $dotnet = Get-SonnyDotnet
        & $dotnet publish src/SonnyWave.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:RestoreLockedMode=true -p:NuGetAuditMode=all @outputFlags -o $out
        if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
        $expected = Get-SonnyHash $payload
    }
    if (-not $Rollback) { Test-SonnyExecutable $payload }
    if ((Get-SonnyHash $payload) -ne $expected) { throw 'Build changed after verification.' }
    if ($VerifyOnly) {
        Get-Item -LiteralPath $payload | Select-Object FullName,Length
        return
    }
    if ($afterExit) {
        # No forced close, startup entry or scheduled task. Discard stale jobs.
        $running = Get-Process -Name 'Sonny wave' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $target }
        foreach ($instance in $running) {
            try {
                Write-Output 'Waiting for this copy of Sonny wave to exit normally.'
                $instance.WaitForExit()
            } finally { $instance.Dispose() }
        }
    }
    # Cache keys for an EXE can depend on the *old* file. Capture before the
    # atomic replace, and notify only when the new file has been verified.
    $shellIcon = $null
    try {
        if (-not ('SonnyWave.Distribution.ShellIcon' -as [type])) {
            Add-Type -Path (Join-Path $PSScriptRoot 'packaging\ShellIcon.cs')
        }
        $shellIcon = [SonnyWave.Distribution.ShellIcon]::new($target)
    } catch { Write-Warning "Could not read the previous player icon: $($_.Exception.Message)" }
    [SonnyWave.Distribution.VersionSlot]::Apply($PSScriptRoot,$payload,$active,$expected)
    if ((Get-SonnyHash $target) -ne $expected) { throw 'Deployed file verification failed.' }
    if ($shellIcon) {
        try { $shellIcon.Refresh() }
        catch { Write-Warning "Player verified, but its Shell icon could not be refreshed: $($_.Exception.Message)" }
    }
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'assets\SonnyWave.ico')) {
        try { & (Join-Path $PSScriptRoot 'packaging\Shortcut.ps1') -ExistingOnly -DesktopDirectory $DesktopDirectory | Write-Verbose }
        catch { Write-Warning "Player verified, desktop shortcut left unchanged: $($_.Exception.Message)" }
    }
    Get-Item -LiteralPath $target | Select-Object FullName,Length
} finally {
    Pop-Location
}
