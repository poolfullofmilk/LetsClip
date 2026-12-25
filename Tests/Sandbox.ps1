param(
    [Parameter(Mandatory)]
    [ValidateSet('Start', 'Show', 'Exit', 'Clean')]
    [string] $Action,
    [Parameter(Mandatory)]
    [string] $Root,
    [string] $Executable,
    [int] $Port = 9588,
    [string] $Cloud = 'http://127.0.0.1:9400',
    [string] $Settings = '{}',
    [switch] $Tray
)

$ErrorActionPreference = 'Stop'
$Root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Root).TrimEnd('\')
$name = if ($Executable -like '*LetsClip_v*') { 'LetsClip' } else { 'LetsClip Debug' }

if ($Action -in 'Show', 'Exit') {
    $hash = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($Root.ToUpperInvariant()))
    $key = ([BitConverter]::ToString($hash) -replace '-', '').Substring(0, 32)
    [Threading.EventWaitHandle]::OpenExisting("$name.$key.$Action").Set() | Out-Null
    return
}

if ($Action -eq 'Clean') {
    $deleted = @((New-Object -ComObject Shell.Application).Namespace(10).Items() |
            Where-Object { "$($_.ExtendedProperty('System.Recycle.DeletedFrom'))\".StartsWith("$Root\", 'OrdinalIgnoreCase') } |
            ForEach-Object Path)
    foreach ($file in $deleted) {
        $record = Join-Path (Split-Path $file) ('$I' + (Split-Path $file -Leaf).Substring(2))
        Remove-Item -LiteralPath $file, $record -Force
    }
    "Removed $($deleted.Count) From The Recycle Bin"
    return
}

$settingsFile = Join-Path $Root "AppData\$name\settings.json"
if (-not (Test-Path $settingsFile)) {
    $clips = Join-Path $Root "Videos\$name"
    New-Item -ItemType Directory -Force $clips, (Split-Path $settingsFile) | Out-Null
    Copy-Item (Join-Path $PSScriptRoot '..\TestClips\*.mp4') $clips
    Rename-Item (Join-Path $clips 'Pattern Game 2026-11-06 21-04-10.mp4') "Pattern Game $(Get-Date -Format yyyy-MM-dd) 00-01-10.mp4"
    Rename-Item (Join-Path $clips 'Pattern Game 2026-11-20 22-31-05.mp4') "Pattern Game $((Get-Date).AddDays(-1).ToString('yyyy-MM-dd')) 22-31-05.mp4"

    $values = @{
        GamesOnly = $true
        Microphone = $false
        SaveByVoice = $false
        SaveSound = $false
        PlayerMuted = $true
        Hotkey = 'F10'
        CloudToken = 'refresh-1'
        CloudUser = 'Test User'
        Window = @{ Left = 2560; Top = 336; Right = 4000; Bottom = 1153; IsMaximized = $false }
    }
    foreach ($property in (ConvertFrom-Json $Settings).PSObject.Properties) {
        $values[$property.Name] = $property.Value
    }
    [IO.File]::WriteAllText($settingsFile, (ConvertTo-Json $values -Depth 9))
}

$env:LETSCLIP_ROOT = $Root
$env:LETSCLIP_CLOUD = $Cloud
$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = "--remote-debugging-port=$Port --disable-features=CalculateNativeWinOcclusion"
if (-not $Executable) { $Executable = Join-Path $PSScriptRoot '..\LetsClip.Desktop\bin\Debug\net11.0-windows\win-x64\LetsClip.Desktop.exe' }
$start = @{ FilePath = (Resolve-Path $Executable).Path; PassThru = $true }
if ($Tray) { $start.ArgumentList = '--tray' }
(Start-Process @start).Id
