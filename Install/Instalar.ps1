param([switch]$EnableStartup, [switch]$Remove)

$ErrorActionPreference = 'Stop'
$folder = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'mrController'
$app = Join-Path $folder 'mrController.exe'
if (Test-Path -LiteralPath $folder) {
    if ((Get-Item -LiteralPath $folder).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Documentos\mrController aponta para outro local.'
    }
}
$running = @(Get-Process -Name mrController -ErrorAction SilentlyContinue | Where-Object Path -eq $app)
if ($running.Count -gt 0) {
    $exitRequest = Start-Process -FilePath $app -ArgumentList '--sair' -Wait -PassThru
    if ($exitRequest.ExitCode -ne 0) {
        foreach ($process in $running | Where-Object MainWindowHandle -ne ([IntPtr]::Zero)) {
            if (-not $process.CloseMainWindow()) { throw 'Feche o mrController antes de continuar.' }
        }
    }
}
foreach ($process in $running) {
    if (-not $process.WaitForExit(6000)) { throw 'O mrController ainda está em execução.' }
}

$usbScript = Join-Path $PSScriptRoot 'Usb.ps1'
$media = Split-Path -Parent $PSScriptRoot
if (-not $Remove -and -not (Test-Path -LiteralPath (Join-Path $media 'mrController.exe'))) {
    throw 'Extraia a pasta inteira do pacote antes de instalar.'
}
$elevatedArgs = "-NoProfile -ExecutionPolicy Bypass -File `"$usbScript`""
if ($Remove) { $elevatedArgs += ' -Remove' }
$powershell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
$usbSetup = Start-Process -FilePath $powershell -Verb RunAs -ArgumentList $elevatedArgs -Wait -PassThru
if ($null -ne $usbSetup.ExitCode -and $usbSetup.ExitCode -ne 0) {
    throw "A configuração USB falhou (código $($usbSetup.ExitCode))."
}
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$taskName = "mrController USB $sid"
$systemFolder = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'mrController'
$protectedExe = Join-Path $systemFolder "mrController.Usb.$sid.exe"
$scheduler = New-Object -ComObject 'Schedule.Service'
$scheduler.Connect()
$usbTask = $null
try { $usbTask = $scheduler.GetFolder('\').GetTask($taskName) }
catch {
    if (([long]$_.Exception.GetBaseException().HResult -band 0xffffffffL) -ne 0x80070002L) { throw }
}
if ($Remove) {
    if ($null -ne $usbTask -or (Test-Path -LiteralPath $protectedExe)) {
        throw 'O auxiliar USB ainda está instalado.'
    }
}
elseif ($null -eq $usbTask -or -not (Test-Path -LiteralPath $protectedExe) -or
    (Get-FileHash -LiteralPath $protectedExe).Hash -ne
    (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'mrController.Usb.exe')).Hash) {
    throw 'O Windows não confirmou a instalação do auxiliar USB.'
}

$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$link = Join-Path ([Environment]::GetFolderPath('Programs')) 'mrController.lnk'
if ($Remove) {
    $registration = (Get-ItemProperty -LiteralPath $run -Name mrController -ErrorAction SilentlyContinue).mrController
    if ($registration -eq "`"$app`" --inicio") {
        Remove-ItemProperty -LiteralPath $run -Name mrController
    }
    if (Test-Path -LiteralPath $link) { Remove-Item -LiteralPath $link }
    foreach ($name in 'mrController.exe','SDL3.dll','Como usar.txt') {
        $path = Join-Path $folder $name
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    Write-Host 'mrController removido.'
    exit 0
}

New-Item -ItemType Directory -Path $folder -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $media 'mrController.exe'),(Join-Path $media 'SDL3.dll'),(Join-Path $media 'Como usar.txt') -Destination $folder -Force
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($link)
$shortcut.TargetPath = $app
$shortcut.WorkingDirectory = $folder
$shortcut.IconLocation = "$app,0"
$shortcut.Description = 'Correção de gatilhos de controles'
$shortcut.Save()
if ($EnableStartup) {
    New-Item -Path $run -Force | Out-Null
    Set-ItemProperty -LiteralPath $run -Name mrController -Value "`"$app`" --inicio"
}
Start-Process -FilePath $app -WorkingDirectory $folder -ArgumentList '--inicio'
Write-Host "Instalado em $folder"
