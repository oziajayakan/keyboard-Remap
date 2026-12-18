Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

Add-Type @"
using System;
using System.Runtime.InteropServices;
public class KeyStateHelper {
    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);
}
"@

$form = New-Object System.Windows.Forms.Form
$form.Text = "Tes Sinyal Keyboard (Z, X, Ctrl)"
$form.Size = New-Object System.Drawing.Size(440, 320)
$form.StartPosition = "CenterScreen"
$form.TopMost = $true
$form.KeyPreview = $true
$form.BackColor = [System.Drawing.Color]::FromArgb(24, 24, 27)
$form.ForeColor = [System.Drawing.Color]::White

$title = New-Object System.Windows.Forms.Label
$title.Text = "Tekan tombol di keyboard untuk cek sinyal:"
$title.Font = New-Object System.Drawing.Font("Segoe UI", 11, [System.Drawing.FontStyle]::Bold)
$title.Location = New-Object System.Drawing.Point(20, 15)
$title.Size = New-Object System.Drawing.Size(390, 25)
$form.Controls.Add($title)

$hint = New-Object System.Windows.Forms.Label
$hint.Text = "Coba tekan A/Spasi dulu untuk pastikan tes aktif, lalu tekan Z, X, Left Ctrl, Right Ctrl."
$hint.Font = New-Object System.Drawing.Font("Segoe UI", 8.5)
$hint.ForeColor = [System.Drawing.Color]::LightGray
$hint.Location = New-Object System.Drawing.Point(20, 42)
$hint.Size = New-Object System.Drawing.Size(390, 32)
$form.Controls.Add($hint)

$keysToTrack = @(
    @{ Name = "Left Ctrl";  VKey = 0xA2; Seen = $false; Label = $null },
    @{ Name = "Right Ctrl"; VKey = 0xA3; Seen = $false; Label = $null },
    @{ Name = "Z";          VKey = 0x5A; Seen = $false; Label = $null },
    @{ Name = "X";          VKey = 0x58; Seen = $false; Label = $null }
)

$y = 85
foreach ($k in $keysToTrack) {
    $lbl = New-Object System.Windows.Forms.Label
    $lbl.Text = "$($k.Name): Belum terdeteksi"
    $lbl.Font = New-Object System.Drawing.Font("Consolas", 11, [System.Drawing.FontStyle]::Bold)
    $lbl.ForeColor = [System.Drawing.Color]::FromArgb(248, 113, 113)
    $lbl.Location = New-Object System.Drawing.Point(25, $y)
    $lbl.Size = New-Object System.Drawing.Size(380, 26)
    $form.Controls.Add($lbl)
    $k.Label = $lbl
    $y += 30
}

$lastKeyLabel = New-Object System.Windows.Forms.Label
$lastKeyLabel.Text = "Tombol terakhir: (belum ada)"
$lastKeyLabel.Font = New-Object System.Drawing.Font("Consolas", 10)
$lastKeyLabel.ForeColor = [System.Drawing.Color]::FromArgb(96, 165, 250)
$lastKeyLabel.Location = New-Object System.Drawing.Point(25, 215)
$lastKeyLabel.Size = New-Object System.Drawing.Size(380, 25)
$form.Controls.Add($lastKeyLabel)

$btnClose = New-Object System.Windows.Forms.Button
$btnClose.Text = "Selesai & Tutup"
$btnClose.Location = New-Object System.Drawing.Point(145, 248)
$btnClose.Size = New-Object System.Drawing.Size(140, 30)
$btnClose.BackColor = [System.Drawing.Color]::FromArgb(59, 130, 246)
$btnClose.ForeColor = [System.Drawing.Color]::White
$btnClose.FlatStyle = "Flat"
$btnClose.Add_Click({ $form.Close() })
$form.Controls.Add($btnClose)

$form.Add_KeyDown({
    param($sender, $e)
    $lastKeyLabel.Text = "Tombol terakhir: $($e.KeyCode) (Code: $($e.KeyValue))"
})

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 40
$timer.Add_Tick({
    foreach ($k in $keysToTrack) {
        $state = [KeyStateHelper]::GetAsyncKeyState($k.VKey)
        $isDown = ($state -band 0x8000) -ne 0
        if ($isDown) {
            $k.Seen = $true
            $k.Label.Text = "$($k.Name): TERTEKAN SEKARANG (OK)"
            $k.Label.ForeColor = [System.Drawing.Color]::FromArgb(74, 222, 128)
        } elseif ($k.Seen) {
            $k.Label.Text = "$($k.Name): Terdeteksi (OK)"
            $k.Label.ForeColor = [System.Drawing.Color]::FromArgb(134, 239, 172)
        }
    }
})
$timer.Start()

[void]$form.ShowDialog()
$timer.Stop()

Write-Output "=== HASIL TES SINYAL KEYBOARD ==="
foreach ($k in $keysToTrack) {
    $status = if ($k.Seen) { "TERDETEKSI (OK)" } else { "TIDAK ADA SINYAL" }
    Write-Output "$($k.Name) : $status"
}
