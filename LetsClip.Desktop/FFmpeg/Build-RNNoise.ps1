$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$work = Join-Path $env:LOCALAPPDATA 'LetsClip-FFmpeg-Build'
$version = '0.2'
$url = "https://github.com/xiph/rnnoise/releases/download/v$version/rnnoise-$version.tar.gz"
$expected = '90FCE4B00B9FF24C08DBFE31B82FFD43BAE383D85C5535676D28B0A2B11C0D37'
$target = Join-Path (Split-Path $PSScriptRoot) 'Voice\rnnoise.dll'

$bash = Join-Path $work 'msys64\usr\bin\bash.exe'
if (-not (Test-Path $bash)) { throw 'Run Build-FFmpeg.ps1 first, it fetches the compiler' }

$source = Join-Path $work "rnnoise-$version.tar.gz"
if (-not (Test-Path $source)) { Invoke-WebRequest $url -OutFile $source }
$actual = (Get-FileHash $source -Algorithm SHA256).Hash
if ($actual -ne $expected) { throw "RNNoise download does not match the pinned hash: $actual" }

$env:MSYSTEM = 'MINGW64'
$env:CHERE_INVOKING = '1'
$script = @"
set -euo pipefail
cd "`$(cygpath -u '$work')"
rm -rf 'rnnoise-$version'
tar xf 'rnnoise-$version.tar.gz'
cd 'rnnoise-$version'
CFLAGS=-O3 ./configure --enable-shared --disable-static --enable-x86-rtcd --disable-examples --disable-doc
make -j`$(nproc) LDFLAGS='-static-libgcc -Wl,-s,--no-insert-timestamp'
objdump -p .libs/librnnoise-0.dll | grep 'DLL Name'
"@
$scriptPath = Join-Path $work 'build-rnnoise.sh'
Set-Content -Encoding ascii $scriptPath $script
& $bash -o igncr -l $scriptPath
if ($LASTEXITCODE -ne 0) { throw "The RNNoise build failed with $LASTEXITCODE" }

Copy-Item (Join-Path $work "rnnoise-$version\.libs\librnnoise-0.dll") $target -Force
Write-Output "Built $target, SHA-256 $((Get-FileHash $target -Algorithm SHA256).Hash)"
