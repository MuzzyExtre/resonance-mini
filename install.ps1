# Resonance Mini — установка: собирает виджет и плеер из исходников встроенным в Windows компилятором C#,
# кладёт их в %LOCALAPPDATA%\ResonanceMini, добавляет ярлыки в меню «Пуск» и запускает виджет.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dir = Join-Path $env:LOCALAPPDATA 'ResonanceMini'
$exe = Join-Path $dir 'ResonanceMini.exe'
$player = Join-Path $dir 'ResonancePlayer.exe'

$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path (Join-Path $fw 'csc.exe'))) { $fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$csc = Join-Path $fw 'csc.exe'
if (-not (Test-Path $csc)) { Write-Host 'Не найден компилятор C# (.NET Framework 4) / C# compiler not found'; exit 1 }
$wpf = Join-Path $fw 'WPF'

New-Item -ItemType Directory -Force $dir | Out-Null
Get-Process ResonanceMini, ResonancePlayer -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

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
$packageZip = [IO.Compression.ZipFile]::OpenRead($webViewPackage)
try {
    foreach ($entry in $webViewFiles.Keys) {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($packageZip.GetEntry($entry), (Join-Path $webViewSdk $webViewFiles[$entry]), $true)
    }
} finally { $packageZip.Dispose() }

foreach ($program in @(@('widget', $exe, 'app.ico'), @('player', $player, 'player.ico'))) {
    $extra = @()
    if ($program[0] -eq 'player') {
        $extra = @('/r:System.Net.Http.dll', '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll', "/r:$fw\Microsoft.VisualBasic.dll",
                   "/r:$webViewSdk\Microsoft.Web.WebView2.Core.dll", "/r:$webViewSdk\Microsoft.Web.WebView2.Wpf.dll",
                   "/resource:$(Join-Path $root 'src\youtube-player\player.html'),EmbeddedWeb.player.html")
        $extra += $webViewFiles.Values | ForEach-Object { "/resource:$webViewSdk\$_,EmbeddedWeb.$_" }
    }
    & $csc @opts @extra "/win32icon:$(Join-Path $root $program[2])" "/out:$($program[1])" (Get-Sources $program[0])
    if ($LASTEXITCODE -ne 0) { Write-Host 'Ошибка сборки / Build failed'; exit 1 }
}

# ярлык в меню «Пуск»
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Resonance Mini.lnk'
$shell = New-Object -ComObject WScript.Shell
$sc = $shell.CreateShortcut($lnk)
$sc.TargetPath = $exe
$sc.WorkingDirectory = $dir
$sc.Description = 'Мини-плеер для рабочего стола'
$sc.Save()
$sc = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'Resonance Плеер.lnk'))
$sc.TargetPath = $player
$sc.WorkingDirectory = $dir
$sc.Description = 'Своя музыка и плейлисты Яндекс Музыки'
$sc.Save()

Start-Process $exe
Write-Host ''
Write-Host 'Готово! Виджет запущен. В меню «Пуск» — Resonance Mini (виджет) и Resonance Плеер.'
Write-Host 'Done! The widget is running. Start menu: Resonance Mini (widget) and Resonance Плеер (player).'
