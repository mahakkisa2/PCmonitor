# 내 PC 모니터 설치
# - 프로그램: %LOCALAPPDATA%\PCMonitor\PCMonitor.exe
# - 기록기: 로그인할 때 30초 뒤 자동 시작 (현재 사용자만, 관리자 권한 불필요)
# - 바탕화면 바로가기: "내 PC 모니터"
param([switch]$BuildOnly)
$ErrorActionPreference = 'Stop'

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$dest = Join-Path $env:LOCALAPPDATA 'PCMonitor'
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
$build = Join-Path $env:TEMP 'PCMonitor-build'
New-Item -ItemType Directory -Force $build | Out-Null

# 1) 아이콘 만들기 (PNG를 담은 .ico)
Add-Type -AssemblyName System.Drawing
$ico = Join-Path $build 'app.ico'
$bmp = New-Object System.Drawing.Bitmap 256, 256
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$g.Clear([System.Drawing.Color]::Transparent)
$bg = New-Object System.Drawing.Drawing2D.GraphicsPath
$r = 56
$bg.AddArc(8, 8, $r, $r, 180, 90); $bg.AddArc(248 - $r, 8, $r, $r, 270, 90)
$bg.AddArc(248 - $r, 248 - $r, $r, $r, 0, 90); $bg.AddArc(8, 248 - $r, $r, $r, 90, 90); $bg.CloseFigure()
$g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(24, 95, 165))), $bg)
$pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), 18
$pen.LineJoin = 'Round'; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
$pts = [System.Drawing.Point[]]@((New-Object System.Drawing.Point 44, 170), (New-Object System.Drawing.Point 92, 120), (New-Object System.Drawing.Point 132, 152), (New-Object System.Drawing.Point 210, 72))
$g.DrawLines($pen, $pts)
$g.Dispose()
$ms = New-Object System.IO.MemoryStream
$bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
$png = $ms.ToArray()
$fs = [System.IO.File]::Create($ico); $bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]1)
$bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([byte]0)
$bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]$png.Length); $bw.Write([UInt32]22)
$bw.Write($png); $bw.Close()

# 2) 컴파일
$exe = Join-Path $build 'PCMonitor.exe'
$srcFiles = Get-ChildItem (Join-Path $here 'src') -Filter *.cs | ForEach-Object { $_.FullName }
& $csc /nologo /target:winexe /optimize+ /codepage:65001 "/out:$exe" "/win32icon:$ico" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /r:System.Management.dll /r:System.Xml.dll /r:Microsoft.CSharp.dll `
    "/r:$fw\System.Windows.Forms.DataVisualization.dll" $srcFiles
if ($LASTEXITCODE -ne 0) { throw "컴파일 실패" }
Write-Output "컴파일 완료: $exe"
if ($BuildOnly) { return }

# 3) 실행 중인 기존 버전 멈추고 복사
$running = Get-Process PCMonitor -ErrorAction SilentlyContinue
$running | Stop-Process -Force
$running | ForEach-Object { $_.WaitForExit(10000) | Out-Null }
New-Item -ItemType Directory -Force $dest | Out-Null
for ($i = 0; $i -lt 20; $i++) {
    try { Copy-Item $exe $dest -Force -ErrorAction Stop; break }
    catch { if ($i -eq 19) { throw }; Start-Sleep -Milliseconds 500 }
}
Copy-Item (Join-Path $here 'uninstall.ps1') $dest -Force
New-Item -ItemType Directory -Force (Join-Path $dest 'src') | Out-Null
Copy-Item (Join-Path $here 'src\*.cs') (Join-Path $dest 'src') -Force
Copy-Item (Join-Path $here 'install.ps1') (Join-Path $dest 'src') -Force
$target = Join-Path $dest 'PCMonitor.exe'

# 4) 로그인할 때 기록기 자동 시작 (30초 뒤)
Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'PCMonitorRecorder' -Value ('"' + $target + '" --record --delay 30')

# 5) 바탕화면 바로가기
$desktop = [Environment]::GetFolderPath('Desktop')
Remove-Item (Join-Path $desktop '내 PC 모니터.lnk') -ErrorAction SilentlyContinue
$lnk = Join-Path $desktop 'PC 비서.lnk'
$sh = New-Object -ComObject WScript.Shell
$sc = $sh.CreateShortcut($lnk)
$sc.TargetPath = $target
$sc.WorkingDirectory = $dest
$sc.IconLocation = "$target,0"
$sc.Description = '컴퓨터를 점검하고 최적의 상태로 지켜 주는 비서'
$sc.Save()

# 6) 기록기 지금 시작
Start-Process -FilePath $target -ArgumentList '--record', '--delay', '0'
Write-Output "설치 완료: $target"
Write-Output "바로가기: $lnk"
