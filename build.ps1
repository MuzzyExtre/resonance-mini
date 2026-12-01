# Resonance Mini — сборка готового exe в папку dist (для раздачи). Программе ничего не нужно,
# кроме .NET Framework 4.8, который уже есть в Windows 10 и 11.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'dist'
$exe = Join-Path $out 'ResonanceMini.exe'

$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path (Join-Path $fw 'csc.exe'))) { $fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$csc = Join-Path $fw 'csc.exe'
$wpf = Join-Path $fw 'WPF'
New-Item -ItemType Directory -Force $out | Out-Null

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
Write-Host "Готово: $exe"
