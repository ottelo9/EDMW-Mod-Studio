# Downloads the pinned DXVK release and extracts the two 32-bit libraries that Mod Studio embeds.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$version = '3.2.1'
$archiveHash = '18798917339C189A6B310F7F72A52FB85BBFFC3B2C947B7934B5D271E522405C'
$libraries = [ordered]@{
    'd3d8.dll' = '0856419C442C9BA5C180AD32F82F45E6D4F90891C8E117CF39CCD07BB8B30CC5'
    'd3d9.dll' = 'A55B3977BE2D0772ACDECAB9C8DD77737CA796482CC9153EBD98E4A915BCFA99'
}

function Test-Hash([string]$Path, [string]$Expected) {
    (Test-Path -LiteralPath $Path -PathType Leaf) -and (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -eq $Expected
}

$build = Join-Path $PSScriptRoot 'build'
$missing = @($libraries.Keys | Where-Object { !(Test-Hash (Join-Path $build $_) $libraries[$_]) })
if ($missing.Count -eq 0) { Write-Host "DXVK $version is up to date."; return }

New-Item -ItemType Directory -Path $build -Force | Out-Null
$archive = Join-Path $build "dxvk-$version.tar.gz"
if (!(Test-Hash $archive $archiveHash)) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/doitsujin/dxvk/releases/download/v$version/dxvk-$version.tar.gz" -OutFile $archive
    if (!(Test-Hash $archive $archiveHash)) {
        Remove-Item -LiteralPath $archive -Force
        throw "The DXVK $version download does not match its expected checksum."
    }
}
# The tar of Windows; a tar from Git would misread the drive letter.
& (Join-Path $env:SystemRoot 'System32\tar.exe') -xf $archive -C $build --strip-components 2 "dxvk-$version/x32/d3d8.dll" "dxvk-$version/x32/d3d9.dll"
if ($LASTEXITCODE -ne 0) { throw "Extracting DXVK failed with exit code $LASTEXITCODE" }
foreach ($name in $libraries.Keys) {
    if (!(Test-Hash (Join-Path $build $name) $libraries[$name])) { throw "The extracted $name does not match its expected checksum." }
}
Write-Host "DXVK $version is ready."
