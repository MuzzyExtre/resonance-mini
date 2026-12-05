# Resonance Mini — сборка готовых exe виджета и плеера в папку dist (для раздачи). Им ничего не нужно,
# кроме .NET Framework 4.8, который уже есть в Windows 10 и 11.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'dist'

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
foreach ($program in @(@('widget', 'ResonanceMini.exe', 'app.ico'), @('player', 'ResonancePlayer.exe', 'player.ico'))) {
    $exe = Join-Path $out $program[1]
    $resources = @()
    if ($program[0] -eq 'player') {
        $resources = @('manifest.json', 'background.js', 'music.js') | ForEach-Object {
            $file = Join-Path $root "src\youtube-extension\$_"
            "/resource:$file,YouTubeExtension.$_"
        }
    }
    & $csc @opts @resources "/win32icon:$(Join-Path $root $program[2])" "/out:$exe" (Get-Sources $program[0])
    if ($LASTEXITCODE -ne 0) { Write-Host 'Ошибка сборки / Build failed'; exit 1 }
    Write-Host "Готово: $exe"
}
