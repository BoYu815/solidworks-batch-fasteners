param([switch]$StartWithSolidWorks, [switch]$Upgrade)
$ErrorActionPreference='Stop'
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run Install.ps1 from a 64-bit Windows PowerShell window opened as Administrator.'
}
if (-not [Environment]::Is64BitProcess) { throw '64-bit PowerShell is required.' }

$dll = Join-Path $PSScriptRoot 'bin\BatchFasteners.dll'
if (-not (Test-Path -LiteralPath $dll)) { throw 'Missing bin\BatchFasteners.dll. Run Build.ps1 first.' }
$id = '{51FF61F1-05D8-4779-91CD-4FE5510232E2}'
$regasm = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
$classKey = "Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Classes\CLSID\$id\InprocServer32"
$oldDll = $null
if (Test-Path -LiteralPath $classKey) {
    $existingPath = (Get-Item -LiteralPath $classKey).GetValue('CodeBase')
    if ($existingPath -and ([uri]$existingPath).LocalPath -ne $dll) {
        if (-not $Upgrade) { throw 'An earlier copy is registered. Run Install.ps1 -Upgrade after unloading that copy.' }
        $oldDll = ([uri]$existingPath).LocalPath
        if (-not (Test-Path -LiteralPath $oldDll) -or [Reflection.AssemblyName]::GetAssemblyName($oldDll).Name -ne 'BatchFasteners') {
            throw 'The existing registration is not a verifiable BatchFasteners installation.'
        }
    }
}

# Use the ASCII source file on both Windows PowerShell 5.1 and PowerShell 7.
$title = -join (25209,37327,32039,22266,20214 | ForEach-Object { [char]$_ })
$startupValue = [int]$StartWithSolidWorks.IsPresent
if (-not $PSBoundParameters.ContainsKey('StartWithSolidWorks')) {
    $previous = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("SOFTWARE\SolidWorks\AddInsStartup\$id")
    if ($null -ne $previous) {
        try { $startupValue = [int]$previous.GetValue('',0) } finally { $previous.Dispose() }
    }
}
$originalErrorPreference = $ErrorActionPreference
try {
    $ErrorActionPreference = 'Continue'
    if ($oldDll) {
        & $regasm $oldDll /unregister /nologo
        if ($LASTEXITCODE -ne 0) { throw 'Could not unregister the earlier copy.' }
    }
    & $regasm $dll /codebase /nologo
    $registrationExit = $LASTEXITCODE
    if ($registrationExit -ne 0 -and $oldDll) { & $regasm $oldDll /codebase /nologo }
} finally { $ErrorActionPreference = $originalErrorPreference }
if ($registrationExit -ne 0) { throw 'COM registration failed.' }
$machineKey = [Microsoft.Win32.Registry]::LocalMachine.CreateSubKey("SOFTWARE\SolidWorks\Addins\$id")
try {
    $machineKey.SetValue('',0,[Microsoft.Win32.RegistryValueKind]::DWord)
    $machineKey.SetValue('Title',$title,[Microsoft.Win32.RegistryValueKind]::String)
    $machineKey.SetValue('Description',$title,[Microsoft.Win32.RegistryValueKind]::String)
} finally { $machineKey.Dispose() }
$userKey = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("SOFTWARE\SolidWorks\AddInsStartup\$id")
try { $userKey.SetValue('',$startupValue,[Microsoft.Win32.RegistryValueKind]::DWord) } finally { $userKey.Dispose() }
Write-Output "Registered $title. Restart SOLIDWORKS, then enable it in Tools > Add-ins."
