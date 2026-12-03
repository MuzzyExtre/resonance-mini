# Resonance Mini — удаление: закрывает виджет и плеер, убирает ярлыки и автозапуск, удаляет файлы (вместе со входом в Яндекс).
Get-Process ResonanceMini, ResonancePlayer -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
foreach ($name in 'Resonance Mini.lnk', 'Resonance Плеер.lnk') {
    $lnk = Join-Path ([Environment]::GetFolderPath('Programs')) $name
    if (Test-Path $lnk) { Remove-Item $lnk -Force }
}
foreach ($run in 'ResonanceMini', 'ResonancePlayer') {
    Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name $run -ErrorAction SilentlyContinue
}
$dir = Join-Path $env:LOCALAPPDATA 'ResonanceMini'
if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
Write-Host 'Resonance Mini удалён / removed'
