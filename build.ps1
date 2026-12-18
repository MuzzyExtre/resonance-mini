# Resonance Mini — сборка готовых exe виджета и плеера в папку dist (для раздачи). Им ничего не нужно,
# кроме .NET Framework 4.8. Встроенный YouTube использует установленный в Windows WebView2 Runtime.
param([string]$GoogleOAuthClient, [switch]$TestLan, [string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = if ($OutputDirectory) { $OutputDirectory } else { Join-Path $root 'dist' }

$googleOAuthResource = ''
if ($GoogleOAuthClient) {
    $googleOAuthFile = (Resolve-Path -LiteralPath $GoogleOAuthClient).Path
    try { $installed = (Get-Content -LiteralPath $googleOAuthFile -Raw | ConvertFrom-Json).installed }
    catch { throw 'Не удалось прочитать JSON клиента Google.' }
    if ($installed.client_id -notmatch '^[A-Za-z0-9._-]+\.apps\.googleusercontent\.com$' -or
        [string]::IsNullOrWhiteSpace($installed.client_secret)) {
        throw 'Для сборки нужен JSON OAuth-клиента Google типа Desktop app.'
    }
    $googleOAuthResource = "/resource:$googleOAuthFile,Resonance.YouTubeOAuth.json"
}

$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path (Join-Path $fw 'csc.exe'))) { $fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$csc = Join-Path $fw 'csc.exe'
$wpf = Join-Path $fw 'WPF'
New-Item -ItemType Directory -Force $out | Out-Null

# размытый фон — композиция Windows (WinRT): нужны метаданные Windows и фасад System.Runtime
$facade = (Get-ChildItem (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Runtime') -Recurse -Filter System.Runtime.dll | Select-Object -First 1).FullName
# две программы: виджет и плеер; общий код — в src, своё у каждой — в src\widget и src\player
function Get-Sources($part) { @('src', "src\$part") | ForEach-Object { Get-ChildItem (Join-Path $root $_) -Filter *.cs } | ForEach-Object { $_.FullName } }
$opts = @('/nologo', '/target:winexe', '/optimize+', '/codepage:65001',
          "/win32manifest:$(Join-Path $root 'app.manifest')",
          "/r:$wpf\PresentationFramework.dll", "/r:$wpf\PresentationCore.dll", "/r:$wpf\WindowsBase.dll", '/r:System.Xaml.dll',
          '/r:System.Web.Extensions.dll', '/r:System.Security.dll', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll',
          '/r:System.Numerics.dll', "/r:$fw\System.Numerics.Vectors.dll", "/r:$fw\System.Runtime.WindowsRuntime.dll", "/r:$fw\System.Runtime.InteropServices.WindowsRuntime.dll", "/r:$facade",
          "/r:$env:WINDIR\System32\WinMetadata\Windows.UI.winmd", "/r:$env:WINDIR\System32\WinMetadata\Windows.Foundation.winmd",
          "/r:$env:WINDIR\System32\WinMetadata\Windows.Media.winmd", "/r:$env:WINDIR\System32\WinMetadata\Windows.Storage.winmd")
# Сборка включает только загрузчик и WPF SDK. Сам WebView2 Runtime обновляется Windows отдельно.
$webViewVersion = '1.0.4370.26'
$webViewSha = '1C0DACAC84B70109B3FD42F90C53A0BA942ABC3A87590D7A4E0CCD86E4A06CF4'
$webViewSdk = Join-Path ([IO.Path]::GetTempPath()) "ResonanceMini.WebView2.$webViewVersion"
New-Item -ItemType Directory -Force $webViewSdk | Out-Null
$webViewPackage = Join-Path $webViewSdk 'webview2.nupkg'
if (-not (Test-Path -LiteralPath $webViewPackage) -or (Get-FileHash -LiteralPath $webViewPackage).Hash -cne $webViewSha) {
    $packageUrl = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$webViewVersion/microsoft.web.webview2.$webViewVersion.nupkg"
    $download = Join-Path $webViewSdk ([Guid]::NewGuid().ToString('N') + '.nupkg')
    Invoke-WebRequest -UseBasicParsing -Uri $packageUrl -OutFile $download
    if ((Get-FileHash -LiteralPath $download).Hash -cne $webViewSha) { throw 'Неверная контрольная сумма пакета WebView2' }
    Move-Item -LiteralPath $download -Destination $webViewPackage -Force
}
$webViewFiles = [ordered]@{
    'lib/net462/Microsoft.Web.WebView2.Core.dll' = 'Microsoft.Web.WebView2.Core.dll'
    'lib/net462/Microsoft.Web.WebView2.Wpf.dll' = 'Microsoft.Web.WebView2.Wpf.dll'
    'runtimes/win-x86/native/WebView2Loader.dll' = 'WebView2Loader.x86.dll'
    'runtimes/win-x64/native/WebView2Loader.dll' = 'WebView2Loader.x64.dll'
    'runtimes/win-arm64/native/WebView2Loader.dll' = 'WebView2Loader.arm64.dll'
    'LICENSE.txt' = 'WebView2.LICENSE.txt'
    'NOTICE.txt' = 'WebView2.NOTICE.txt'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
# Декодер PCM для эквалайзера. Библиотека и лицензия вшиты в exe.
$audioPkg = Join-Path $webViewSdk 'naudio.1.10.0.nupkg'
$audioHash = 'E4A80EED41DAD794695F9C114432DE4667D20BDFA80825AA94D159708CF29217'
if (-not (Test-Path $audioPkg) -or (Get-FileHash $audioPkg).Hash -ne $audioHash) {
    Invoke-WebRequest -UseBasicParsing -Uri 'https://api.nuget.org/v3-flatcontainer/naudio/1.10.0/naudio.1.10.0.nupkg' -OutFile $audioPkg
    if ((Get-FileHash $audioPkg).Hash -ne $audioHash) { throw 'Неверная контрольная сумма NAudio' }
}
$audioDll = Join-Path $webViewSdk 'NAudio.dll'
$audioZip = [IO.Compression.ZipFile]::OpenRead($audioPkg)
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($audioZip.GetEntry('lib/net35/NAudio.dll'), $audioDll, $true)
} finally { $audioZip.Dispose() }
$packageZip = [IO.Compression.ZipFile]::OpenRead($webViewPackage)
try {
    foreach ($entry in $webViewFiles.Keys) {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($packageZip.GetEntry($entry), (Join-Path $webViewSdk $webViewFiles[$entry]), $true)
    }
} finally { $packageZip.Dispose() }

foreach ($program in @(@('widget', 'ResonanceMini.exe', 'app.ico'), @('player', 'ResonancePlayer.exe', 'player.ico'))) {
    if ($TestLan -and $program[0] -ne 'player') { continue }
    $exe = Join-Path $out $program[1]
    $extra = @()
    if ($program[0] -eq 'player') {
        $extra = @("/r:$env:WINDIR\System32\WinMetadata\Windows.Devices.winmd", '/r:System.Net.Http.dll' , '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll', "/r:$fw\Microsoft.VisualBasic.dll",
                   "/r:$webViewSdk\Microsoft.Web.WebView2.Core.dll", "/r:$webViewSdk\Microsoft.Web.WebView2.Wpf.dll",
                   "/resource:$(Join-Path $root 'src\youtube-player\player.html'),EmbeddedWeb.player.html")
        $extra += @("/r:$audioDll", "/resource:$audioDll,Audio.NAudio.dll", "/resource:$(Join-Path $root 'licenses\NAudio.txt'),Audio.NAudio.LICENSE.txt")
        $extra += $webViewFiles.Values | ForEach-Object { "/resource:$webViewSdk\$_,EmbeddedWeb.$_" }
        if ($googleOAuthResource) { $extra += $googleOAuthResource }
    }
    if ($TestLan) {
        $exe = Join-Path $out 'LanTests.exe'
        $opts[1] = '/target:exe'
        $extra += @('/define:LAN_TESTS', '/main:LanTests', (Join-Path $root 'tests\LanTests.cs'))
    }
    & $csc @opts "/out:$exe" @extra "/win32icon:$(Join-Path $root $program[2])" (Get-Sources $program[0])
    if ($LASTEXITCODE -ne 0) { Write-Host 'Ошибка сборки / Build failed'; exit 1 }
    Write-Host "Готово: $exe"
    if ($TestLan) {
        & $exe
        if ($LASTEXITCODE -ne 0) { throw 'Проверка локальной сети не прошла' }
    }
}
