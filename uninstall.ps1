# Resonance Mini — удаление: закрывает программу, убирает ярлык и автозапуск, удаляет файлы (вместе со входом в Яндекс).
Get-Process ResonanceMini -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Resonance Mini.lnk'
if (Test-Path $lnk) { Remove-Item $lnk -Force }
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'ResonanceMini' -ErrorAction SilentlyContinue
$dir = Join-Path $env:LOCALAPPDATA 'ResonanceMini'
if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
Write-Host 'Resonance Mini удалён / removed'
