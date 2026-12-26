# -*- coding: utf-8 -*-
"""在桌面创建「大字时钟.lnk」快捷方式（自绘图标取自 exe 内嵌图标）"""
import base64
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
EXE = os.path.join(HERE, "BigClock.exe")

ps = r"""
$ErrorActionPreference = 'Stop'
$ws = New-Object -ComObject WScript.Shell
$desktop = [Environment]::GetFolderPath('Desktop')
$lnkPath = Join-Path $desktop '大字时钟.lnk'
$lnk = $ws.CreateShortcut($lnkPath)
$lnk.TargetPath = '__EXE__'
$lnk.WorkingDirectory = '__DIR__'
$lnk.IconLocation = '__EXE__,0'
$lnk.Description = '大字时钟 · 桌面置顶悬浮窗'
$lnk.WindowStyle = 1
$lnk.Save()
Write-Output ("shortcut: " + $lnkPath)

$check = $ws.CreateShortcut($lnkPath)
Write-Output ("target: " + $check.TargetPath)
Write-Output ("icon:   " + $check.IconLocation)
""".replace("__EXE__", EXE).replace("__DIR__", HERE)

encoded = base64.b64encode(ps.encode("utf-16-le")).decode("ascii")
r = subprocess.run(["powershell.exe", "-NoProfile", "-EncodedCommand", encoded],
                   capture_output=True, text=True, encoding="mbcs", errors="replace")
print(r.stdout.strip())
if r.returncode != 0 or r.stderr.strip():
    print("STDERR:", r.stderr.strip())
    sys.exit(r.returncode or 1)
