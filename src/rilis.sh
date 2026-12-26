#!/bin/sh
# Pakai: sh src/rilis.sh 1.0.1 "catatan perubahan"
# Menaikkan versi, membangun ulang, dan mengisi folder rilis/. Setelah itu commit dan push.
set -e
V="$1"; N="${2:-Perbaikan}"; [ -n "$V" ] || { echo "Isi nomor versi, misalnya 1.0.1"; exit 1; }
cd "$(dirname "$0")"; R=../rilis
sed -i "s/Version(\"[0-9.]*\")/Version(\"$V.0\")/" Common.cs
sh build.sh
mkdir -p "$R/$V"; cp ../build/*.exe "$R/$V/"
{ echo "versi=$V"; echo "catatan=$N"; for f in PrinterKantor.exe PrinterKantorService.exe; do echo "$f=$(sha256sum "$R/$V/$f" | cut -d' ' -f1)"; done; } > "$R/versi.txt"
T=$(mktemp -d); mkdir "$T/PrinterKantor"; cp ../build/* ../BACA-DULU.txt "$T/PrinterKantor/"
rm -f "$R/PrinterKantor.zip"; Z="$(cd "$R" && pwd)/PrinterKantor.zip"; (cd "$T" && zip -qr "$Z" PrinterKantor); rm -rf "$T"
cat "$R/versi.txt"
