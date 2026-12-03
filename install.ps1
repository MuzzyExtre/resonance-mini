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
foreach ($program in @(@('widget', $exe, 'app.ico'), @('player', $player, 'player.ico'))) {
    & $csc @opts "/win32icon:$(Join-Path $root $program[2])" "/out:$($program[1])" (Get-Sources $program[0])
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
