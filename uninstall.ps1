# 내 PC 모니터 삭제
# 실행: 이 파일을 마우스 오른쪽 클릭 → "PowerShell에서 실행"
# 자동 시작, 바탕화면 바로가기, 프로그램과 모든 기록을 지워요.
$dest = Join-Path $env:LOCALAPPDATA 'PCMonitor'
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'PCMonitorRecorder' -ErrorAction SilentlyContinue
Get-Process PCMonitor -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
foreach ($n in '내 PC 모니터.lnk', 'PC 비서.lnk') { Remove-Item (Join-Path ([Environment]::GetFolderPath('Desktop')) $n) -ErrorAction SilentlyContinue }
Remove-Item $dest -Recurse -Force -ErrorAction SilentlyContinue
Write-Output 'PC 비서를 삭제했어요.'
