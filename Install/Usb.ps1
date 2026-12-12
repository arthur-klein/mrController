param([switch]$Remove)

$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Esta etapa precisa das permissões de administrador.'
}

$sid = $identity.User.Value
$taskName = "mrController USB $sid"
$directory = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'mrController'
$protectedExe = Join-Path $directory "mrController.Usb.$sid.exe"
$scheduler = New-Object -ComObject 'Schedule.Service'
$scheduler.Connect()
$root = $scheduler.GetFolder('\')

if (Test-Path -LiteralPath $directory) {
    if ((Get-Item -LiteralPath $directory).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'A pasta do auxiliar USB aponta para outro local.'
    }
}

if ($Remove) {
    try { $root.DeleteTask($taskName, 0) }
    catch {
        if (([long]$_.Exception.GetBaseException().HResult -band 0xffffffffL) -ne 0x80070002L) { throw }
    }
    if (Test-Path -LiteralPath $protectedExe) { Remove-Item -LiteralPath $protectedExe }
    exit 0
}

if (-not (Test-Path -LiteralPath $directory)) {
    New-Item -ItemType Directory -Path $directory | Out-Null
}
if (Test-Path -LiteralPath $protectedExe) {
    if ((Get-Item -LiteralPath $protectedExe).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'O caminho do auxiliar USB aponta para outro arquivo.'
    }
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'mrController.Usb.exe') -Destination $protectedExe -Force

$definition = $scheduler.NewTask(0)
$definition.RegistrationInfo.Description = 'Reconecta a porta USB do controle compatível a pedido do mrController.'
$definition.Principal.UserId = $sid
$definition.Principal.LogonType = 3
$definition.Principal.RunLevel = 1
$definition.Settings.AllowDemandStart = $true
$definition.Settings.DisallowStartIfOnBatteries = $false
$definition.Settings.StopIfGoingOnBatteries = $false
$definition.Settings.ExecutionTimeLimit = 'PT30S'
$definition.Settings.MultipleInstances = 2
$action = $definition.Actions.Create(0)
$action.Path = $protectedExe
$action.Arguments = '$(Arg0)'
$action.WorkingDirectory = $directory
$descriptor = "O:BAG:SYD:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGX;;;$sid)"
$null = $root.RegisterTaskDefinition($taskName, $definition, 6, $sid, $null, 3, $descriptor)
