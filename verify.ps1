param(
    [switch] $Online,
    [switch] $PersonalLibrary,
    [switch] $CompareAppearance,
    [switch] $Silent,
    [switch] $Candidate
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'packaging\Tools.ps1')
$dotnet = Get-SonnyDotnet
Push-Location -LiteralPath $PSScriptRoot
try {
    & $dotnet build tests/WidgetChecks.csproj -c Release -p:RestoreLockedMode=true -p:NuGetAuditMode=all --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    $runner = 'tests/bin/Release/net10.0-windows10.0.19041.0/WidgetChecks.dll'
    $checks = @('default', 'state', 'output', 'local-art', 'account', 'network', 'library', 'interactions', 'vinyl', 'drag', 'ui', 'motion', 'quiet-import', 'recommendations', 'qq-playback', 'quiet-webaudio', 'experience', 'preferences', 'recovery', 'restart', 'screens', 'workspace', 'link', 'geometry', 'shell', 'stress', 'visual')
    if ($Silent) {
        # Keep the user's desktop, foreground, external media players and audio settings untouched.
        $checks = @('quiet-audio', 'state', 'output', 'local-art', 'account', 'network', 'library', 'interactions', 'vinyl', 'drag', 'ui', 'motion', 'quiet-import', 'recommendations', 'qq-playback', 'quiet-webaudio', 'quiet-settings', 'recovery',
            'restart', 'workspace', 'stress', 'quiet-visual')
    }
    $checks += @('startup-checks','hover-response','hearts','release-gates','setup-storage','media-buttons')
    if ($PersonalLibrary -and (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Sonny wave\Recovery\before-1.0.0.zip'))) {
        $checks += 'restore-copy'
    }
    if ($PersonalLibrary) { $checks += 'migration' } else { $checks += 'storage' }
    if ($Online -and $Silent) {
        $checks += @('quiet-panel','daily-site','quiet-website')
        if ($PersonalLibrary) { $checks += @('quiet-cloud','check-import') }
    } elseif ($Online) {
        $checks += @('links', 'tools', 'panel', 'cache', 'website')
        if ($PersonalLibrary) { $checks += @('cloud','check-import') }
    }
    foreach ($check in $checks) {
        Write-Output "Checking $check"
        if ($check -eq 'default') { & $dotnet $runner }
        else { & $dotnet $runner "--$check" }
        if ($LASTEXITCODE -ne 0) { throw "Failed check $check" }
    }

    if ($CompareAppearance) {
        # Four deterministic, paused views from the original workstation. Fonts and WPF
        # rasterization can vary across installations, so this gate is explicitly opt-in.
        $expected = @{
            'fixed-cd-dark.png' = '7EA4B1D5723220D639C18C4C69FA262F688297C37F0C7973834A86092A42E34F'
            'fixed-cd-light.png' = '73D9B04EF2076B48D2EB5F465DAD9E01F19F777B7394657F7680F8910DDB2E82'
            'fixed-vinyl-dark.png' = '674258AD391E6D9BEC9425DB7F20F423873F365C067A1A4B010AA4DCEBF597E6'
            'fixed-vinyl-light.png' = 'CEB676D73AFCE6291F519E5F18815C5E41283BC617A9BCAF7D87C10D01359A99'
        }
        foreach ($item in $expected.GetEnumerator()) {
            $hash = (Get-FileHash -LiteralPath (Join-Path '.check' $item.Key) -Algorithm SHA256).Hash
            if ($hash -ne $item.Value) { throw "Appearance differs from original baseline for $($item.Key)" }
        }
        Write-Output 'OK all four reference renders match'
    }
    & (Join-Path $PSScriptRoot 'build.ps1') -VerifyOnly -Candidate:$Candidate
    Write-Output "OK $($checks.Count) test groups and published package"
} finally {
    Pop-Location
}
