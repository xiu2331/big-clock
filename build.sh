#!/usr/bin/env bash
# 编译大字时钟。依赖：.NET Framework 4.x 的 csc + 4.7.2 参考程序集（Windows 自带）
set -e
cd "$(dirname "$0")"

CSC="/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe"
REF="C:/Program Files (x86)/Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2"

# 若旧实例在运行，先结束（避免覆盖 exe 失败）
if tasklist 2>/dev/null | grep -qi "^BigClock.exe"; then
  powershell.exe -NoProfile -Command "Stop-Process -Name BigClock -Force -ErrorAction SilentlyContinue"
  sleep 1
fi

"$CSC" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 \
  /win32icon:BigClock.ico /win32manifest:app.manifest \
  /resource:ui.xaml,ui.xaml \
  /out:BigClock.exe \
  /r:"$REF/PresentationFramework.dll" \
  /r:"$REF/PresentationCore.dll" \
  /r:"$REF/WindowsBase.dll" \
  /r:"$REF/System.Xaml.dll" \
  /r:System.dll /r:System.Core.dll \
  BigClock.cs

echo "build ok: $(ls -l BigClock.exe | awk '{print $5}') bytes"
