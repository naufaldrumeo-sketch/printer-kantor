# Printer Kantor

Berbagi printer USB ke PC lain lewat WiFi, tanpa sharing bawaan Windows. Untuk Windows 8-11 64-bit.

**[Unduh PrinterKantor.zip](rilis/PrinterKantor.zip)** lalu ikuti [BACA-DULU.txt](BACA-DULU.txt).

## Cara kerja
Layanan di PC induk menerima data cetak di TCP 9100 dan meneruskannya ke printer USB. PC klien memakai driver aslinya dengan port TCP/IP standar Windows. PC induk dicari lewat UDP 19100. Layanan kecil di PC klien memeriksa PC induk tiap 30 detik dan mengarahkan printer ke IP baru bila berubah. Firewall dibuka hanya untuk jaringan lokal.

## Merilis versi baru
Di Linux dengan `mono-mcs`, `binutils-mingw-w64-x86-64`, `gcc`, dan `zip`:

    sh src/rilis.sh 1.0.1 "catatan perubahan"
    git add -A && git commit -m "Rilis 1.0.1" && git push

Aplikasi membaca `rilis/versi.txt` di branch `main`. Repo harus publik.

Folder paket klien berisi driver Epson dan alamat jaringan kantor, jadi jangan diunggah ke sini.
