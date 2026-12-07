param(
    [Parameter(Mandatory)] [string]$Installer,
    [Parameter(Mandatory)] [string]$PublishedExecutable,
    [Parameter(Mandatory)] [string]$LogDirectory
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'This test requires Windows.' }
$installerPath = (Resolve-Path -LiteralPath $Installer).ProviderPath
$publishedPath = (Resolve-Path -LiteralPath $PublishedExecutable).ProviderPath
$smokePath = Join-Path $PSScriptRoot 'Smoke.ps1'
if (-not (Test-Path -LiteralPath $smokePath -PathType Leaf)) { throw 'Smoke.ps1 is missing.' }
$appDir = Join-Path $env:LOCALAPPDATA 'Programs\Precue'
$installedExe = Join-Path $appDir 'Precue.exe'
$uninstaller = Join-Path $appDir 'unins000.exe'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{A894F9B4-FA21-41BE-BE72-E29A5E19F5B8}_is1'
$extensions = @('.flp', '.fst', '.bmp', '.dib', '.zip')
$verbPaths = @($extensions | ForEach-Object { "HKCU:\Software\Classes\SystemFileAssociations\$_\shell\FlpDetector.Scan" })

# Never touch an existing installation or an existing copy's menu registrations.
if (Test-Path -LiteralPath $appDir) { throw "Installation directory already exists: $appDir" }
if (Test-Path -LiteralPath $uninstallKey) { throw "Installation tracking key already exists: $uninstallKey" }
foreach ($key in $verbPaths) {
    if (Test-Path -LiteralPath $key) { throw "Explorer verb already exists: $key" }
}

function Get-AssociationSnapshot {
    $snapshot = @{}
    foreach ($extension in $extensions) {
        $classKey = "HKCU:\Software\Classes\$extension"
        $choiceKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\$extension\UserChoice"
        $classValue = if (Test-Path -LiteralPath $classKey) { (Get-Item -LiteralPath $classKey).GetValue('') } else { $null }
        $choiceValue = if (Test-Path -LiteralPath $choiceKey) { (Get-Item -LiteralPath $choiceKey).GetValue('ProgId') } else { $null }
        $snapshot[$extension] = @($classValue, $choiceValue)
    }
    return $snapshot
}

function Assert-AssociationsUnchanged($Before, $After) {
    foreach ($extension in $extensions) {
        for ($i = 0; $i -lt 2; $i++) {
            if ($Before[$extension][$i] -cne $After[$extension][$i]) {
                throw "Default association changed for $extension"
            }
        }
    }
}

New-Item -ItemType Directory -Force -Path $LogDirectory | Out-Null
$logPath = (Resolve-Path -LiteralPath $LogDirectory).ProviderPath
$before = Get-AssociationSnapshot
$problems = [Collections.Generic.List[string]]::new()
try {
    $installLog = Join-Path $logPath 'install.log'
    $process = Start-Process -FilePath $installerPath -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/LOG=`"$installLog`"") -Wait -PassThru -WindowStyle Hidden
    if ($process.ExitCode -ne 0) { throw "Installer exited with code $($process.ExitCode)." }
    if (-not (Test-Path -LiteralPath $installedExe -PathType Leaf)) { throw 'Installed executable is missing.' }
    if (-not (Test-Path -LiteralPath $uninstaller -PathType Leaf)) { throw 'Installed uninstaller is missing.' }
    if ((Get-FileHash -LiteralPath $installedExe -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $publishedPath -Algorithm SHA256).Hash) {
        throw 'Installed executable does not match the published executable.'
    }
    if (-not (Test-Path -LiteralPath $uninstallKey)) { throw 'Apps uninstall entry is missing.' }
    $appEntry = Get-ItemProperty -LiteralPath $uninstallKey
    if ($appEntry.DisplayName -ne 'Precue') { throw 'Apps entry has an unexpected display name.' }
    $expectedCommand = '"' + $installedExe + '" --scan "%1"'
    foreach ($key in $verbPaths) {
        if (-not (Test-Path -LiteralPath $key)) { throw "Explorer verb is missing: $key" }
        $verb = Get-Item -LiteralPath $key
        if ($verb.GetValue('MUIVerb') -ne 'Scan with Precue' -or $verb.GetValue('MultiSelectModel') -ne 'Single' -or
            -not ($verb.GetValueNames() -contains 'NeverDefault') -or $verb.GetValue('NeverDefault') -ne '') {
            throw "Explorer verb values are incorrect: $key"
        }
        $commandKey = Join-Path $key 'command'
        if (-not (Test-Path -LiteralPath $commandKey) -or (Get-Item -LiteralPath $commandKey).GetValue('') -cne $expectedCommand) {
            throw "Explorer command is incorrect: $key"
        }
    }
    Assert-AssociationsUnchanged $before (Get-AssociationSnapshot)
    & (Join-Path $PSHOME 'pwsh.exe') -NoProfile -File $smokePath -Executable $installedExe
    if ($LASTEXITCODE -ne 0) { throw 'Installed scanner smoke tests failed.' }
    Write-Host 'Installed executable, Apps entry, menu registrations, associations, and scan smoke tests passed.'
} catch {
    $problems.Add("Installation verification: $($_.Exception.Message)")
} finally {
    if (Test-Path -LiteralPath $uninstaller -PathType Leaf) {
        try {
            $uninstallLog = Join-Path $logPath 'uninstall.log'
            $process = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$uninstallLog`"") -Wait -PassThru -WindowStyle Hidden
            if ($process.ExitCode -ne 0) { $problems.Add("Uninstaller exited with code $($process.ExitCode).") }
        } catch { $problems.Add("Uninstaller failed: $($_.Exception.Message)") }
    } else {
        $problems.Add('The generated uninstaller was not available for cleanup.')
    }
    foreach ($key in @($uninstallKey) + $verbPaths) {
        if (Test-Path -LiteralPath $key) { $problems.Add("Registry key remains after cleanup: $key") }
    }
    if (Test-Path -LiteralPath $appDir) { $problems.Add("Installation directory remains after cleanup: $appDir") }
    try { Assert-AssociationsUnchanged $before (Get-AssociationSnapshot) }
    catch { $problems.Add("Cleanup verification: $($_.Exception.Message)") }
}
if ($problems.Count -gt 0) { throw ($problems -join [Environment]::NewLine) }
Write-Host 'Uninstall cleanup passed.'
