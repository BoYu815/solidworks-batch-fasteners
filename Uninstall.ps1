$ErrorActionPreference='Stop'
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -or -not [Environment]::Is64BitProcess) {
    throw 'Run Uninstall.ps1 from a 64-bit Windows PowerShell window opened as Administrator.'
}
$dll = Join-Path $PSScriptRoot 'bin\BatchFasteners.dll'
if (-not (Test-Path -LiteralPath $dll)) { throw 'Keep the original bin\BatchFasteners.dll available for unregistration.' }
$id = '{51FF61F1-05D8-4779-91CD-4FE5510232E2}'
$classKey = "Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Classes\CLSID\$id\InprocServer32"
if (Test-Path -LiteralPath $classKey) {
    $existingPath = (Get-Item -LiteralPath $classKey).GetValue('CodeBase')
    if ($existingPath -and ([uri]$existingPath).LocalPath -ne $dll) { throw 'Run the uninstaller from the registered copy of this package.' }
}
$regasm = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
$originalErrorPreference = $ErrorActionPreference
try {
    $ErrorActionPreference = 'Continue'
    & $regasm $dll /unregister /nologo
    $unregistrationExit = $LASTEXITCODE
} finally { $ErrorActionPreference = $originalErrorPreference }
if ($unregistrationExit -ne 0) { throw 'COM unregistration failed.' }
foreach ($root in 'HKLM:\SOFTWARE\SolidWorks\Addins','HKCU:\SOFTWARE\SolidWorks\AddInsStartup') {
    $key = Join-Path $root $id
    if (Test-Path -LiteralPath $key) { Remove-Item -LiteralPath $key }
}
Write-Output 'Batch Fasteners was unregistered.'
