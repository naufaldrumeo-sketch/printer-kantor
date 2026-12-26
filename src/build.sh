#!/bin/sh
# Butuh: mono-mcs, binutils-mingw-w64-x86-64
set -e
cd "$(dirname "$0")"; O=../build; mkdir -p $O
printf '1 ICON "app.ico"\n1 24 "app.manifest"\n' > app.rc
sed 's/requireAdministrator/asInvoker/' app.manifest > svc.manifest
printf '1 ICON "app.ico"\n1 24 "svc.manifest"\n' > svc.rc
for x in app svc; do x86_64-w64-mingw32-windres --preprocessor=gcc --preprocessor-arg=-E --preprocessor-arg=-xc --preprocessor-arg=-DRC_INVOKED -O res $x.rc $x.res; done
F="-sdk:4.5 -platform:x64 -optimize+ -r:System.dll,System.Core.dll,System.ServiceProcess.dll"
mcs $F -target:exe -win32res:svc.res -r:System.Management.dll -out:$O/PrinterKantorService.exe Common.cs Native.cs Follow.cs Service.cs
mcs $F -target:winexe -win32res:app.res -r:System.Drawing.dll,System.Windows.Forms.dll,System.Management.dll -out:$O/PrinterKantor.exe Common.cs Native.cs Follow.cs Updater.cs App.cs
cp app.config $O/PrinterKantor.exe.config; cp app.config $O/PrinterKantorService.exe.config
