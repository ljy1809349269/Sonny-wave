#Requires -Version 7.0
# Explicit opt-in. This uses msiexec with fresh product codes, an isolated
# per-user registry key, test programs and redirects every output to .check.
[CmdletBinding()]
param([Parameter(Mandatory)][switch]$ExerciseMsi,[switch]$Legacy)
$ErrorActionPreference='Stop'
if (!$ExerciseMsi) { throw 'Select -ExerciseMsi to run the isolated Windows Installer lifecycle.' }
$project=Split-Path -Parent $PSScriptRoot
. (Join-Path $project 'packaging\Tools.ps1')
$env:DOTNET_ROOT=Split-Path -Parent (Get-SonnyDotnet)
$env:DOTNET_ROLL_FORWARD='Major'
$work=Join-Path $project '.check'
$null=[IO.Directory]::CreateDirectory($work)
if ((Get-Item -LiteralPath $work -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {throw 'Linked test directory'}
$uid=[guid]::NewGuid().ToString('N')
$root=Join-Path $work "msi-$uid"
$profileDir=Join-Path $root 'profile'
$desktop=Join-Path $root 'desktop'
$normal=Join-Path $root 'default'
$custom=Join-Path $root '中文 目录'
$cache=Join-Path $root '本机 Cache'
$key="Software\SonnyWave-Tests-$uid"
$rk="HKCU:\$key"
$testLogonKey="$key-Startup"
$logonState=Join-Path $root 'logon-state.txt'
$wix=Join-Path $project '.tools\wix\wix.exe'
$ui=Join-Path $project '.tools\wix\WixToolset.UI.wixext.dll'
$upgrade=[guid]::NewGuid().ToString('D')
$component=[guid]::NewGuid().ToString('D')
function Require-SonnyTest([bool]$Test,[string]$Name) {
    if (!$Test){throw "MSI lifecycle check: $Name"}
    Write-Output "OK $Name"
}
if ((Test-Path -LiteralPath $root) -or (Test-Path -LiteralPath $rk)){throw 'Fixture must be unique'}
"Test workspace: $root"
foreach ($path in $profileDir,$desktop,$cache) { $null=[IO.Directory]::CreateDirectory($path) }
$redirect=Join-Path $root 'SetupPlatform.cs'
$stub=Join-Path $root 'Stub.cs'
$payload=Join-Path $root 'Sonny wave.exe'
$assembly=Join-Path $root 'actions'
[IO.File]::WriteAllText($redirect,@"
namespace SonnyWave.Setup {
    internal static class SetupPlatform {
        internal const string Key = @"$key";
        internal static string Home => @"$profileDir";
        internal static string DefaultInstall => @"$normal";
        internal static string Desktop => @"$desktop";
        internal static bool Busy() => false;
        // Keep registry operations in the action process. The shell running
        // the test may have a different virtualized view of the same user.
        internal static void UpdateStartup(string previous, string next) {
            const string key = @"$testLogonKey";
            const string manifest = @"$logonState";
            var user = Microsoft.Win32.Registry.CurrentUser;
            using (var prior=user.OpenSubKey(key))
                if (prior != null) throw new System.InvalidOperationException("Fixture collision");
            string result;
            try {
                var seed = System.IO.File.Exists(manifest) ? System.IO.File.ReadAllText(manifest) : "";
                System.IO.File.Delete(manifest);
                if (seed.Length>0)
                    using (var value=user.CreateSubKey(key)) value.SetValue("Sonny wave",seed);
                StartupEntry.UpdateInstaller(previous, next, key);
                using (var checkedKey=user.OpenSubKey(key))
                    result=checkedKey?.GetValue("Sonny wave") as string ?? "";
            } finally { user.DeleteSubKey(key,false); }
            System.IO.File.WriteAllText(manifest,result);
        }
    }
}
"@)
[IO.File]::WriteAllText($stub,'internal static class Stub { static void Main() {} }')
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo /platform:x64 /target:winexe "/out:$payload" $stub
if($LASTEXITCODE){throw 'Fixture build failed'}
& (Join-Path $project 'packaging\BuildSetup.ps1') -OutputDirectory $assembly -PlatformSource $redirect
$actions=Join-Path $assembly 'SonnySetup.CA.dll'
function Write-SonnyFixture([string]$xml,[string]$name) {
    $xml=$xml.Replace('07AE7E97-424D-4F12-A1BA-9A4070D6421F',$upgrade).Replace('81B8FC04-7027-41A2-8CB5-3F64925A80DC',$component)
    $xml=$xml.Replace('Software\Sonny wave\Installer',$key).Replace('<Package Name="Sonny wave"',('<Package Name="Sonny test '+$uid+'"'))
    $xml=$xml.Replace('<Property Id="ARPPRODUCTICON"','<Property Id="ARPSYSTEMCOMPONENT" Value="1" /><Property Id="ARPPRODUCTICON"')
    $xml=$xml.Replace('<StandardDirectory Id="ProgramMenuFolder" />','').Replace('Directory="ProgramMenuFolder"','Directory="FixtureMenu"')
    $xml=$xml.Replace('<Component Id="Player"','<Directory Id="FixtureMenu" Name="Test Menu" /><Component Id="Player"')
    $xml=$xml.Replace('Name="Sonny wave Player"',('Name="SonnyTest-'+$uid+'"'))
    if($xml -match 'ProgramMenuFolder|Software\\Sonny wave\\Installer|07AE7E97|81B8FC04|DesktopFolder|<Package Name="Sonny wave"' -or
       !$xml.Contains($key) -or !$xml.Contains($upgrade) -or !$xml.Contains('Directory="FixtureMenu"')){throw 'Isolation failed'}
    $source=Join-Path $root "$name.wxs"
    [IO.File]::WriteAllText($source,$xml)
    return $source
}
$current=Write-SonnyFixture ([IO.File]::ReadAllText((Join-Path $project 'packaging\SonnyWave.wxs'))) 'test'
$versions=@('1.0.1','1.0.2','1.0.3')
if ($Legacy) {
    # Use the release's actual table layout, allowing only this known source.
    $blob='2b71fdd6bb5467b1d61e62869213021d644d319b'
    if ((git -C $project rev-parse 'v1.0.0:packaging/SonnyWave.wxs') -cne $blob) { throw 'Fetch the v1.0.0 tag before -Legacy' }
    $old=(git -C $project cat-file blob $blob) -join [Environment]::NewLine
    if ($LASTEXITCODE) { throw 'Missing 1.0.0 package definition' }
    $safeDefault=[Security.SecurityElement]::Escape($normal)
    $legacySource=Write-SonnyFixture ($old.Replace('<Feature Id=',('<SetDirectory Id="InstallFolder" Value="'+$safeDefault+'" /><Feature Id='))) 'legacy'
    $versions=@('1.0.0')+$versions
}
$msi=@{}
$products=@{}
$installer=New-Object -ComObject WindowsInstaller.Installer
function Invoke-SonnyTestMsi([string]$Label,[string]$Version,[string]$Verb,[string[]]$Options=@(),[switch]$Fail) {
    $file=$msi[$Version]
    if(!$file -or !$file.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Invalid fixture'}
    $log=Join-Path $root "$Label.log"
    $cli=@($Verb,('"' + $file + '"'),'/qn','/norestart','REBOOT=ReallySuppress','/L*v',('"' + $log + '"'))+$Options
    $p=Start-Process -FilePath (Join-Path $env:WINDIR 'System32\msiexec.exe') -ArgumentList $cli -WindowStyle Hidden -PassThru -Wait
    try {
        if((!$Fail -and $p.ExitCode -ne 0) -or ($Fail -and $p.ExitCode -eq 0)) {throw "$Label returned $($p.ExitCode)"}
        "MSI $Label exit=$($p.ExitCode)"
    } finally {$p.Dispose()}
}
Push-Location -LiteralPath $project
try {
    foreach($version in $versions){
        $source=if ($version -eq '1.0.0') { $legacySource } else { $current }
        $msi[$version]=Join-Path $root "$version.msi"
        & $wix build $source -arch x64 -culture zh-CN -ext $ui -d "ProductVersion=$version" -d "Payload=$payload" -d "SetupActions=$actions" -pdbtype none -intermediateFolder (Join-Path $root "work-$version") -o $msi[$version]
        if($LASTEXITCODE){throw 'Build test MSI failed.'}
        $db=$installer.OpenDatabase($msi[$version],0)
        try {
            $v=$db.OpenView('SELECT `Property`, `Value` FROM `Property`')
            $v.Execute()
            $props=@{}
            while ($rec=$v.Fetch()) { $props[$rec.StringData(1)]=$rec.StringData(2);$null=[Runtime.InteropServices.Marshal]::ReleaseComObject($rec) }
            $v.Close();$null=[Runtime.InteropServices.Marshal]::ReleaseComObject($v)
            if($props.ProductName -ne "Sonny test $uid" -or $props.UpgradeCode -ne "{$upgrade}" -or $props.ARPSYSTEMCOMPONENT -ne '1' -or
               $props.ProductVersion -ne $version -or $props.ALLUSERS -or $installer.ProductState($props.ProductCode) -ne -1) { throw 'Fixture identity conflict' }
            $products[$version]=$props.ProductCode
        } finally { $null=[Runtime.InteropServices.Marshal]::ReleaseComObject($db) }
    }
    $keep=Join-Path $profileDir 'library.db'
    $lnk=Join-Path $desktop 'Sonny wave.lnk'
    $alt=Join-Path $desktop 'Sonny wave (安装版).lnk'
    $portable=Join-Path $custom 'Sonny wave.exe'
    [IO.File]::WriteAllText($keep,'fixture only')
    [IO.File]::WriteAllText($lnk,'unrelated')
    $options=@(('INSTALLFOLDER="'+$custom+'"'),('CACHEFOLDER="'+$cache+'"'),'DESKTOPSHORTCUT=1')
    Invoke-SonnyTestMsi 'invalid' '1.0.1' '/i' @(('INSTALLFOLDER="'+$profileDir+'"')) -Fail
    Require-SonnyTest (!(Test-Path -LiteralPath $rk) -and [IO.File]::ReadAllText($keep) -eq 'fixture only') 'bad target rejected'
    if ($Legacy) {
        Invoke-SonnyTestMsi 'legacy' '1.0.0' '/i'
        $prior=Get-ItemProperty -LiteralPath $rk
        Require-SonnyTest ($prior.Version -eq '1.0.0' -and !$prior.InstallFolder -and !$prior.DesktopLink -and
            (Test-Path -LiteralPath (Join-Path $normal 'Sonny wave.exe'))) 'legacy registry with only Version'
    }
    Invoke-SonnyTestMsi 'install' '1.0.1' '/i' $options
    if ($Legacy) {
        Require-SonnyTest ($installer.ProductState($products['1.0.0']) -lt 1 -and !(Test-Path -LiteralPath (Join-Path $normal 'Sonny wave.exe')) -and
            [IO.File]::ReadAllText($keep) -eq 'fixture only') 'legacy upgrade moved the program and retained the existing database'
    }
    Require-SonnyTest ((Get-SonnyHash $portable) -eq (Get-SonnyHash $payload) -and (Test-Path -LiteralPath (Join-Path $custom 'Test Menu\Sonny wave.lnk'))) 'custom target and isolated Start menu'
    $values=Get-ItemProperty -LiteralPath $rk
    Require-SonnyTest ([IO.File]::ReadAllText($logonState) -ceq '') 'setup never enables logon by default'
    [IO.File]::WriteAllText($logonState,('"'+$portable+'" --startup'))
    Require-SonnyTest ($values.InstallFolder.TrimEnd('\') -eq $custom -and $values.DesktopLink -eq 'alt' -and
        (Test-Path -LiteralPath $alt) -and [IO.File]::ReadAllText($lnk) -eq 'unrelated') 'alternate link and registry'
    $selection=Join-Path $profileDir 'cache-location.txt'
    Require-SonnyTest ([IO.File]::ReadAllLines($selection)[3] -eq $cache) 'cache choice saved after commit'
    $state=Get-SonnyHash $selection
    Invoke-SonnyTestMsi 'repair' '1.0.1' '/fa'
    Require-SonnyTest ((Get-SonnyHash $selection) -eq $state -and (Test-Path -LiteralPath $portable)) 'repair retained preferences and path'
    Invoke-SonnyTestMsi 'upgrade' '1.0.2' '/i' @('DESKTOPSHORTCUT=0')
    Require-SonnyTest ([IO.File]::ReadAllText($logonState) -ceq ('"'+$portable+'" --startup')) 'repair and upgrade keep existing logon choice'
    Require-SonnyTest ((Get-ItemProperty -LiteralPath $rk).Version -eq '1.0.2' -and (Test-Path -LiteralPath $portable) -and
        !(Test-Path -LiteralPath $alt) -and (Get-SonnyHash $selection) -eq $state -and [IO.File]::ReadAllText($keep) -eq 'fixture only') 'major upgrade retained data, changed shortcut choice'
    $relocated=Join-Path $root 'updated player'
    $updated=Join-Path $relocated 'Sonny wave.exe'
    Invoke-SonnyTestMsi 'move' '1.0.3' '/i' @(('INSTALLFOLDER="'+$relocated+'"'))
    Require-SonnyTest ([IO.File]::ReadAllText($logonState) -ceq ('"'+$updated+'" --startup')) 'upgrade redirects the owned logon command'
    Require-SonnyTest (!(Test-Path -LiteralPath $portable) -and (Test-Path -LiteralPath $updated) -and
        !(Test-Path -LiteralPath $alt) -and (Get-SonnyHash $selection) -eq $state) 'move on upgrade retired prior custom path and retained opt-out'
    Invoke-SonnyTestMsi 'downgrade' '1.0.1' '/i' -Fail
    Invoke-SonnyTestMsi 'remove' '1.0.3' '/x' @('WAVEERASE=confirmed')
    Require-SonnyTest ([IO.File]::ReadAllText($logonState) -ceq '') 'uninstall removes only the owned command'
    Require-SonnyTest (!(Test-Path -LiteralPath $updated) -and [IO.File]::ReadAllText($keep) -eq 'fixture only' -and
        (Get-SonnyHash $selection) -eq $state -and [IO.File]::ReadAllText($lnk) -eq 'unrelated') 'silent removal retained personal data and unowned items'
    [IO.File]::WriteAllText($logonState,'unrelated')
    Invoke-SonnyTestMsi 'default-install' '1.0.1' '/i' @('DESKTOPSHORTCUT=0')
    Require-SonnyTest ((Test-Path -LiteralPath (Join-Path $normal 'Sonny wave.exe')) -and !(Test-Path -LiteralPath $alt)) 'default install without desktop shortcut'
    Invoke-SonnyTestMsi 'default-remove' '1.0.1' '/x'
    Require-SonnyTest ([IO.File]::ReadAllText($logonState) -ceq 'unrelated') 'a different logon command survives install and removal'
    Require-SonnyTest (!(Test-Path -LiteralPath $rk) -and [IO.File]::ReadAllText($keep) -eq 'fixture only') 'clean MSI deregistration'
} finally {
    try {
        foreach($version in $products.Keys){
            if($installer.ProductState($products[$version]) -ge 1){
                Invoke-SonnyTestMsi "cleanup-$version" $version '/x'
            }
            if ($installer.ProductState($products[$version]) -ge 1){throw "Test MSI remains for $version"}
        }
    } finally {
        $null=[Runtime.InteropServices.Marshal]::ReleaseComObject($installer)
        Pop-Location
    }
}
