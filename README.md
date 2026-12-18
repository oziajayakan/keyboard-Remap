<div align="center">

# ⌨️ KEYBOARD REMAP — SMART KEY & SOUND FX

### *Solusi ringan untuk tombol Ctrl, Z, dan X yang mati + efek suara ketik & klik mouse. 100% offline, tanpa UAC, dan langsung jalan di background.*

[![Platform](https://img.shields.io/badge/OS-Windows%2010%20%2F%2011-0078D6?style=for-the-badge&logo=windows)](https://microsoft.com/windows)
[![Offline](https://img.shields.io/badge/Mode-100%25%20Offline%20%7C%200%20Install-a855f7?style=for-the-badge)](https://github.com/oziajayakan/keyboard-Remap)
[![Build](https://img.shields.io/badge/Single%20EXE-C%23%20Win32%20Hook-c084fc?style=for-the-badge)](https://github.com/oziajayakan/keyboard-Remap/releases)
[![Saweria](https://img.shields.io/badge/Saweria-Traktir%20Kopi-E3A008?style=for-the-badge&logo=coffee&logoColor=black)](https://saweria.co/kyokundesu)

<br/>

**[📦 Releases](https://github.com/oziajayakan/keyboard-Remap/releases)** • **[☕ Saweria](https://saweria.co/kyokundesu)**

</div>

---

## ✨ Apaan ini?

Aplikasi **1 file `.exe` mandiri** untuk mengatasi tombol **Ctrl, Z, dan X** yang mati/rusak secara hardware di keyboard laptop, sekaligus ngasih **efek suara ketik & klik mouse** yang renyah. Dibangun dengan **C# Low-Level Win32 Hook**—**100% offline, tanpa perlu install AutoHotkey/PowerToys, tanpa pop-up perizinan (UAC), dan super enteng**.

- **100% Offline & Ringan.** Berjalan diam-diam di System Tray dengan konsumsi RAM minimal.
- **Efek Suara Ketik & Klik Mouse.** Suara ketikan mekanikal & klik mouse tertanam langsung di dalam `.exe` (bisa di-ON/OFF kapan saja lewat System Tray).
- **Siap Startup & Taskbar.** Tinggal taruh di folder Startup Windows atau Pin to Taskbar tanpa pop-up konfirmasi.

---

## ⌨️ Mapping Tombol

| Kombinasi Asli | Fungsi Baru | Keterangan |
| :--- | :--- | :--- |
| **`CapsLock`** | **`Ctrl`** | `CapsLock + A / C / V / S` untuk Select All, Copy, Paste, Save |
| **`Alt + C`** | **`z`** | `Shift + Alt + C` untuk huruf kapital `Z` |
| **`Alt + V`** | **`x`** | `Shift + Alt + V` untuk huruf kapital `X` |
| **`CapsLock + Alt + C`** | **`Ctrl + Z`** | Undo bersih tanpa bentrok menu `Alt` |
| **`CapsLock + Alt + V`** | **`Ctrl + X`** | Cut bersih tanpa bentrok menu `Alt` |
| **`Win + Alt + V`** | **`Win + X`** | Buka Power User Menu (tekan `U` 2x untuk Shutdown) |

---

## ⚡ Fitur Utama

- **🔌 Low-Level Keyboard & Mouse Hook**:
  - Mencegat input di level sistem Windows sebelum sampai ke aplikasi, jadi tidak bentrok dengan shortcut menu bawaan seperti `Alt + V` (View) di Word/VS Code/Browser.
- **🔊 Sound Efek Terintegrasi (System Tray Toggle)**:
  - Klik kanan ikon di **System Tray** (pojok kanan bawah) → pilih **`Sound Efek: ON / OFF`** untuk menyalakan atau mematikan suara ketik & klik mouse secara instan.
- **📦 Single Executable + Custom Icon**:
  - Semua aset suara (`key.wav`, `mouse.wav`) dan ikon (`app.ico`) tertanam langsung di dalam `KeyboardRemap.exe`.

---

## 🛠 Cara Pasang & Pake

### 1. Clone Repo
```bash
git clone https://github.com/oziajayakan/keyboard-Remap.git
cd keyboard-Remap
```

### 2. Compile Sendiri (Opsional, tanpa Visual Studio)
Cukup pakai compiler `.NET Framework` bawaan Windows 10/11:
```powershell
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /win32icon:app.ico /resource:key.wav,key.wav /resource:mouse.wav,mouse.wav /out:KeyboardRemap.exe /reference:System.Windows.Forms.dll /reference:System.Drawing.dll KeyboardRemap.cs
```

### 3. Jalankan & Pasang di Startup
- Klik ganda **`KeyboardRemap.exe`** (langsung aktif di System Tray).
- Untuk **Pin to Taskbar**: klik kanan `KeyboardRemap.exe` → **Pin to taskbar**.
- Untuk **Auto-Start**: buat shortcut `KeyboardRemap.exe` ke folder `shell:startup`.

---

## ☕ Support Developer

Kalo tools ini ngebantu kerjaan lu pas keyboard lagi bermasalah, traktir kopi di sini:

<div align="center">

[![Dukung kyoajh](https://img.shields.io/badge/Saweria-Dukung%20kyoajh-E3A008?style=for-the-badge&logo=coffee&logoColor=black)](https://saweria.co/kyokundesu)

</div>
<div align="center">👆👆👆👆👆</div>

---

<div align="center">
  <sub>Created by <a href="https://github.com/oziajayakan">@oziajayakan</a></sub>
</div>
