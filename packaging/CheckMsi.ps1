param([Parameter(Mandatory)][string] $Installer,[Parameter(Mandatory)][string] $ExpectedVersion)
$ErrorActionPreference = 'Stop'
$engine = New-Object -ComObject WindowsInstaller.Installer
$db = $engine.OpenDatabase([IO.Path]::GetFullPath($Installer),0)
function Read-SonnyMsiTable([string] $Table, [string[]] $Columns) {
    $quoted = $Columns | ForEach-Object { [char]96 + $_ + [char]96 }
    $sql = 'SELECT ' + ($quoted -join ', ') + ' FROM ' + [char]96 + $Table + [char]96
    $view = $db.OpenView($sql)
    try {
        $null = $view.Execute()
        while ($record = $view.Fetch()) {
            try {
                $row = [ordered]@{}
                foreach ($index in 1..$Columns.Count) { $row[$Columns[$index-1]] = $record.StringData($index) }
                [pscustomobject]$row
            } finally {
                $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($record)
            }
        }
    } finally {
        $null = $view.Close()
        $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($view)
    }
}

function Assert-SonnyPackage([bool] $Condition,[string] $What) {
    if (-not $Condition) { throw "Unexpected MSI configuration: $What" }
}
function Test-SonnyInstallerControls {
    # Inspect the compiled tables, including the event sequence and keyboard
    # loop. This never invokes an installation or changes the current user.
    $views = @(Read-SonnyMsiTable 'Dialog' @('Dialog','Control_First','Control_Default','Control_Cancel','Width','Height'))
    $controls = @(Read-SonnyMsiTable 'Control' @('Dialog_','Control','Type','Control_Next','Attributes','X','Y','Width','Height','Text'))
    $events = @(Read-SonnyMsiTable 'ControlEvent' @('Dialog_','Control_','Event','Argument','Condition','Ordering'))
    $routes = @{ 'Finished.Done' = 'EndDialog=Return' }
    $flow = @{ Finished = @('Done') }
    $defaults = @{ Finished='Done' }
    foreach ($name in $flow.Keys) {
        $view = @($views | Where-Object Dialog -eq $name)
        $order = $flow[$name]
        Assert-SonnyPackage ($view.Count -eq 1 -and $view[0].Control_First -eq $order[0] -and
            $view[0].Control_Default -eq $defaults[$name] -and $view[0].Control_Cancel -eq $order[-1]) "key bindings on $name"
        $items = @($controls | Where-Object Dialog_ -eq $name)
        $buttons = @($items | Where-Object Type -eq 'PushButton')
        Assert-SonnyPackage ($buttons.Count -eq $order.Count) "button count on $name"
        foreach ($control in $items) {
            $x = [int]$control.X
            $y = [int]$control.Y
            $right = $x + [int]$control.Width
            $bottom = $y + [int]$control.Height
            Assert-SonnyPackage ($x -ge 0 -and $y -ge 0 -and $right -le [int]$view[0].Width -and
                $bottom -le [int]$view[0].Height) "$name.$($control.Control) clipped"
            if ($control.Type -ne 'PushButton') { continue }
            $key = "$name.$($control.Control)"
            $i = [Array]::IndexOf($order, $control.Control)
            $next = if ($order.Count -gt 1) { $order[($i+1) % $order.Count] } else { '' }
            Assert-SonnyPackage ($i -ge 0 -and $control.Control_Next -eq $next -and
                ([int]$control.Attributes -band 3) -eq 3 -and $control.Text.Trim().Length -gt 0) "disabled or unreachable $key"
            foreach ($other in $items) {
                if ($control.Control -eq $other.Control) { continue }
                Assert-SonnyPackage ($right -le [int]$other.X -or $bottom -le [int]$other.Y -or
                    $x -ge ([int]$other.X + [int]$other.Width) -or $y -ge ([int]$other.Y + [int]$other.Height)) "$key overlaps another control"
            }
            $actions = @($events | Where-Object { $_.Dialog_ -eq $name -and $_.Control_ -eq $control.Control } |
                Sort-Object -Property { [int]$_.Ordering })
            $route = foreach ($entry in $actions) {
                Assert-SonnyPackage ($entry.Condition -eq '1') "conditional event on $key"
                $entry.Event + '=' + $entry.Argument
            }
            Assert-SonnyPackage (($route -join ';') -ceq $routes[$key]) "button events on $key"
        }
    }
    Write-Output 'OK MSI completion dialog, button route, tab order, visibility and bounds'
}
try {
    $props=@{}
    Read-SonnyMsiTable 'Property' @('Property','Value') | ForEach-Object { $props[$_.Property]=$_.Value }
    Assert-SonnyPackage ($props.ProductVersion -eq $ExpectedVersion -and $props.ProductName -eq 'Sonny wave') 'identity'
    Assert-SonnyPackage ($props.UpgradeCode -eq '{07AE7E97-424D-4F12-A1BA-9A4070D6421F}' -and $props.ProductLanguage -eq '2052') 'upgrade family / language'
    Assert-SonnyPackage (-not $props.ALLUSERS -and $props.MSIRESTARTMANAGERCONTROL -eq 'Disable') 'user scope or restart'
    $tables=@((Read-SonnyMsiTable '_Tables' @('Name')).Name)
    foreach ($t in 'ServiceInstall','ServiceControl','RemoveRegistry','Environment','IniFile','MoveFiles','DuplicateFile') {
        Assert-SonnyPackage ($t -notin $tables) "unexpected table $t"
    }
    $dirs=@(Read-SonnyMsiTable 'Directory' @('Directory','Directory_Parent','DefaultDir')|Where-Object Directory -eq 'INSTALLFOLDER')
    Assert-SonnyPackage ($dirs.Count -eq 1 -and $dirs[0].Directory_Parent -eq 'LocalAppDataFolder' -and ($dirs[0].DefaultDir -split '\|')[-1] -eq 'Sonny wave Player') 'profile isolation'
    $assets=@(Read-SonnyMsiTable 'File' @('File','FileName'))
    Assert-SonnyPackage ($assets.Count -eq 1 -and $assets[0].File -eq 'PlayerExe' -and ($assets[0].FileName -split '\|')[-1] -eq 'Sonny wave.exe') 'payload allowlist'
    $cleanup=@(Read-SonnyMsiTable 'RemoveFile' @('FileName','DirProperty','InstallMode'))
    Assert-SonnyPackage ($cleanup.Count -eq 1 -and -not $cleanup[0].FileName -and $cleanup[0].DirProperty -eq 'INSTALLFOLDER' -and $cleanup[0].InstallMode -eq 2) 'uninstall scope'
    $registry=@(Read-SonnyMsiTable 'Registry' @('Root','Key','Name','Value'))
    $reg=@{Version='[ProductVersion]';InstallFolder='[INSTALLFOLDER]';DesktopLink='[WaveLink]'}
    Assert-SonnyPackage ($registry.Count -eq 3) 'registry row count'
    foreach ($row in $registry) {
        Assert-SonnyPackage ($row.Root -eq 1 -and $row.Key -ceq 'Software\Sonny wave\Installer' -and
            $reg.ContainsKey($row.Name) -and $row.Value -ceq $reg[$row.Name]) 'per-user preferences'
        $reg.Remove($row.Name)
    }
    foreach ($p in 'INSTALLFOLDER','CACHEFOLDER','DESKTOPSHORTCUT','WAVEERASE') {
        Assert-SonnyPackage ($p -cin ($props.SecureCustomProperties -split ';') -and !$props.ContainsKey($p)) "unforced options $p"
    }
    $programs = @(Read-SonnyMsiTable 'CustomAction' @('Action','Type','Source','Target'))
    $allowed = @{WaveChoose=1;WavePlan=1;WaveFinish=65}
    Assert-SonnyPackage ($programs.Count -eq 3) 'custom action count'
    foreach ($action in $programs) {
        Assert-SonnyPackage ($action.Source -ceq 'SetupCode' -and $action.Target -ceq $action.Action -and
            $allowed.ContainsKey($action.Action) -and $allowed[$action.Action] -eq [int]$action.Type) 'setup action allowlist'
        $allowed.Remove($action.Action)
    }
    $setupUI = @(Read-SonnyMsiTable 'InstallUISequence' @('Action','Condition','Sequence'))
    $wizard = @($setupUI | Where-Object Action -eq 'WaveChoose')
    Assert-SonnyPackage ($wizard.Count -eq 1 -and [int]$wizard[0].Sequence -lt [int]($setupUI|Where-Object Action -eq 'CostInitialize').Sequence -and
        $wizard[0].Condition -ceq 'UILevel = 5 AND NOT RESUME AND NOT REINSTALL AND NOT UPGRADINGPRODUCTCODE') 'interactive wizard only'
    $execution = @(Read-SonnyMsiTable 'InstallExecuteSequence' @('Action','Condition','Sequence'))
    $guard = ($execution|Where-Object Action -eq 'WavePlan')
    $post = ($execution|Where-Object Action -eq 'WaveFinish')
    Assert-SonnyPackage ($guard -and !$guard.Condition -and [int]$guard.Sequence -lt [int]($execution|Where-Object Action -eq 'CostInitialize').Sequence -and
        $post.Condition -ceq 'WavePlanned AND NOT UPGRADINGPRODUCTCODE' -and [int]$post.Sequence -gt [int]($execution|Where-Object Action -eq 'InstallFinalize').Sequence) 'validated before costing, user changes only after success'
    $shortcut=@(Read-SonnyMsiTable 'Shortcut' @('Shortcut','Directory_','Target'))
    Assert-SonnyPackage ($shortcut.Count -eq 1 -and $shortcut[0].Directory_ -eq 'ProgramMenuFolder' -and $shortcut[0].Target -eq '[#PlayerExe]') 'shortcut scope'
    $seq=@{}
    Read-SonnyMsiTable 'InstallExecuteSequence' @('Action','Sequence') | ForEach-Object { $seq[$_.Action]=[int]$_.Sequence }
    Assert-SonnyPackage ($seq.RemoveExistingProducts -gt $seq.InstallInitialize -and $seq.RemoveExistingProducts -lt $seq.InstallFinalize) 'upgrade transaction'
    $dialogs=@((Read-SonnyMsiTable 'InstallUISequence' @('Action')).Action)
    foreach($name in 'WaveChoose','ProgressDlg','Finished','FatalError','UserExit') {
        Assert-SonnyPackage ($name -in $dialogs) "dialog $name"
    }
    $upgrades = @(Read-SonnyMsiTable 'Upgrade' @('UpgradeCode','VersionMin','VersionMax','ActionProperty'))
    $downgrade = @($upgrades | Where-Object ActionProperty -eq 'WIX_DOWNGRADE_DETECTED')
    $upgrade = @($upgrades | Where-Object ActionProperty -eq 'WIX_UPGRADE_DETECTED')
    $conditions = @((Read-SonnyMsiTable 'LaunchCondition' @('Condition')).Condition)
    Assert-SonnyPackage ($downgrade.Count -eq 1 -and $downgrade[0].UpgradeCode -eq $props.UpgradeCode -and
        $downgrade[0].VersionMin -eq $ExpectedVersion -and 'NOT WIX_DOWNGRADE_DETECTED' -in $conditions) 'downgrade prevention'
    Assert-SonnyPackage ($upgrade.Count -eq 1 -and $upgrade[0].UpgradeCode -eq $props.UpgradeCode -and
        $upgrade[0].VersionMax -eq $ExpectedVersion) 'earlier release detection'
    Assert-SonnyPackage ('Installed OR (VersionNT64 AND CURRENTWINBUILD >= 19041)' -in $conditions) 'target Windows build'
    Test-SonnyInstallerControls
    Write-Output 'OK MSI scope, payload, install / repair UI, upgrade transaction, shortcut and removal allowlist'
} finally {
    $null=[Runtime.InteropServices.Marshal]::ReleaseComObject($db)
    $null=[Runtime.InteropServices.Marshal]::ReleaseComObject($engine)
}
