$ErrorActionPreference = 'Stop'
$temp = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString('N') + '.zip')
try {
    Invoke-WebRequest -UseBasicParsing 'https://github.com/libsdl-org/SDL/releases/download/release-3.4.22/SDL3-3.4.22-win32-x64.zip' -OutFile $temp
    if ((Get-FileHash -LiteralPath $temp).Hash -ne '274a51d063f1e66dc4a529af80e52e5f9de382be3f045b84f0560d76b277f417') {
        throw 'SDL3: SHA-256 inesperado.'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($temp)
    try {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('SDL3.dll'),
            (Join-Path (Split-Path -Parent $PSScriptRoot) 'SDL3.dll'), $true)
    } finally { $zip.Dispose() }
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
}
