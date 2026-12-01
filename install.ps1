# Resonance Mini — установка: собирает программу из исходников встроенным в Windows компилятором C#,
# кладёт её в %LOCALAPPDATA%\ResonanceMini, добавляет ярлык в меню «Пуск» и запускает.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dir = Join-Path $env:LOCALAPPDATA 'ResonanceMini'
$exe = Join-Path $dir 'ResonanceMini.exe'

$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path (Join-Path $fw 'csc.exe'))) { $fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$csc = Join-Path $fw 'csc.exe'
if (-not (Test-Path $csc)) { Write-Host 'Не найден компилятор C# (.NET Framework 4) / C# compiler not found'; exit 1 }
$wpf = Join-Path $fw 'WPF'

New-Item -ItemType Directory -Force $dir | Out-Null
Get-Process ResonanceMini -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

# размытый фон — композиция Windows (WinRT): нужны метаданные Windows и фасад System.Runtime
$facade = (Get-ChildItem (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Runtime') -Recurse -Filter System.Runtime.dll | Select-Object -First 1).FullName
$src = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }
$opts = @('/nologo', '/target:winexe', '/optimize+', '/codepage:65001', "/out:$exe",
          "/win32icon:$(Join-Path $root 'app.ico')", "/win32manifest:$(Join-Path $root 'app.manifest')",
          "/r:$wpf\PresentationFramework.dll", "/r:$wpf\PresentationCore.dll", "/r:$wpf\WindowsBase.dll", '/r:System.Xaml.dll',
          '/r:System.Web.Extensions.dll', '/r:System.Security.dll', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll',
          '/r:System.Numerics.dll', "/r:$fw\System.Numerics.Vectors.dll", "/r:$fw\System.Runtime.WindowsRuntime.dll", "/r:$facade",
          "/r:$env:WINDIR\System32\WinMetadata\Windows.UI.winmd", "/r:$env:WINDIR\System32\WinMetadata\Windows.Foundation.winmd",
          "/r:$env:WINDIR\System32\WinMetadata\Windows.Media.winmd", "/r:$env:WINDIR\System32\WinMetadata\Windows.Storage.winmd")
& $csc @opts $src
if ($LASTEXITCODE -ne 0) { Write-Host 'Ошибка сборки / Build failed'; exit 1 }

# ярлык в меню «Пуск»
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Resonance Mini.lnk'
$shell = New-Object -ComObject WScript.Shell
$sc = $shell.CreateShortcut($lnk)
$sc.TargetPath = $exe
$sc.WorkingDirectory = $dir
$sc.Description = 'Мини-плеер для рабочего стола'
$sc.Save()

Start-Process $exe
Write-Host ''
Write-Host 'Готово! Плеер запущен; он есть в меню «Пуск» как Resonance Mini.'
Write-Host 'Done! The player is running; find it in the Start menu as Resonance Mini.'
