$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$url = 'https://github.com/poolfullofmilk/LetsClip/releases/download/ffmpeg/ffmpeg.zip'
$expected = 'F2B96F32D9BF9ADAABDE2CD3749BF437EF2F8021EDF597530EB6EBC2EA9017A6'
$target = $PSScriptRoot
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("LetsClip-FFmpeg-" + [guid]::NewGuid().ToString('N'))

New-Item -ItemType Directory $work | Out-Null
try {
    $zip = Join-Path $work 'ffmpeg.zip'
    Invoke-WebRequest $url -OutFile $zip
    $actual = (Get-FileHash $zip -Algorithm SHA256).Hash
    if ($actual -ne $expected) {
        throw "FFmpeg download does not match the pinned hash: $actual"
    }

    Expand-Archive $zip -DestinationPath $work
    $root = Get-ChildItem $work -Directory | Select-Object -First 1
    Remove-Item (Join-Path $target '*.dll'), (Join-Path $target '*.exe') -ErrorAction SilentlyContinue
    Get-ChildItem (Join-Path $root.FullName 'bin') | Copy-Item -Destination $target -Force
    Copy-Item (Join-Path $root.FullName 'LICENSE.txt') (Join-Path $target 'LICENSE.txt') -Force

    $version = (& (Join-Path $target 'ffmpeg.exe') -version | Select-Object -First 1).Split(' ')[2]
    Write-Output "FFmpeg $version for LetsClip ready in $target"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
