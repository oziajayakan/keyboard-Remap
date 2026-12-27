#![windows_subsystem = "windows"]

use eframe::egui;
use rodio::{Decoder, OutputStream, OutputStreamHandle, Sink, Source};
use serde::{Deserialize, Serialize};
use std::collections::HashMap;
use std::io::Cursor;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, OnceLock};
use std::thread;
use std::time::Duration;
use tray_icon::menu::{Menu, MenuEvent, MenuItem, PredefinedMenuItem};
use tray_icon::{Icon as TrayIconImg, MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent};
use windows_sys::Win32::Foundation::{HINSTANCE, LPARAM, LRESULT, WPARAM};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{
    keybd_event, GetAsyncKeyState, MapVirtualKeyW, KEYEVENTF_EXTENDEDKEY, KEYEVENTF_KEYUP,
    MAPVK_VK_TO_VSC,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CallNextHookEx, DispatchMessageW, GetMessageW, PeekMessageW, SetWindowsHookExW,
    TranslateMessage, UnhookWindowsHookEx, HHOOK, KBDLLHOOKSTRUCT, MSG, PM_REMOVE,
    WH_KEYBOARD_LL, WH_MOUSE_LL, WM_KEYDOWN, WM_KEYUP, WM_LBUTTONDOWN, WM_MBUTTONDOWN,
    WM_RBUTTONDOWN, WM_SYSKEYDOWN, WM_SYSKEYUP,
};

const LLKHF_INJECTED: u32 = 0x10;
const VK_CAPITAL: u32 = 0x14;
const VK_SHIFT: i32 = 0x10;
const VK_LSHIFT: u32 = 0xA0;
const VK_RSHIFT: u32 = 0xA1;
const VK_CONTROL: i32 = 0x11;
const VK_LCONTROL: u32 = 0xA2;
const VK_MENU: i32 = 0x12;
const VK_LMENU: u32 = 0xA4;
const VK_RMENU: u32 = 0xA5;
const VK_LWIN: u32 = 0x5B;
const VK_RWIN: u32 = 0x5C;
const VK_C: u32 = 0x43;
const VK_V: u32 = 0x56;
const VK_Z: u32 = 0x5A;
const VK_X: u32 = 0x58;

static KEY1_WAV: &[u8] = include_bytes!("../../keyboard-fix/key1.wav");
static KEY2_WAV: &[u8] = include_bytes!("../../keyboard-fix/key2.wav");
static KEY3_WAV: &[u8] = include_bytes!("../../keyboard-fix/key3.wav");
static KEY4_WAV: &[u8] = include_bytes!("../../keyboard-fix/key4.wav");
static MOUSE_LEFT_WAV: &[u8] = include_bytes!("../../keyboard-fix/mouse.wav");
static MOUSE_RIGHT_WAV: &[u8] = include_bytes!("../../keyboard-fix/mouse_right.wav");
static LOGO_PNG: &[u8] = include_bytes!("../../keyboard-fix/logo.png");

#[derive(Clone, Serialize, Deserialize, PartialEq, Eq)]
struct CustomComboRule {
    mod_vk: u32, // 0 = Tanpa, VK_LCONTROL = Ctrl/Caps, VK_LMENU = Alt, VK_LSHIFT = Shift
    src_vk: u32,
    dst_vk: u32,
}

#[derive(Clone, Serialize, Deserialize)]
struct AppConfig {
    sound_enabled: bool,
    volume: u32,
    remap_caps_to_ctrl: bool,
    remap_alt_c: bool,
    remap_alt_v: bool,
    remap_ctrl_alt_cv: bool,
    remap_win_alt_v: bool,
    custom_map: HashMap<u32, u32>,
    #[serde(default)]
    custom_combos: Vec<CustomComboRule>,
}

impl Default for AppConfig {
    fn default() -> Self {
        Self {
            sound_enabled: true,
            volume: 85,
            remap_caps_to_ctrl: true,
            remap_alt_c: true,
            remap_alt_v: true,
            remap_ctrl_alt_cv: true,
            remap_win_alt_v: true,
            custom_map: HashMap::new(),
            custom_combos: Vec::new(),
        }
    }
}

fn config_path() -> PathBuf {
    let appdata = std::env::var("APPDATA").unwrap_or_else(|_| ".".to_string());
    PathBuf::from(appdata).join("KeyboardRemap").join("config.json")
}

fn load_config() -> AppConfig {
    let p = config_path();
    if let Ok(data) = std::fs::read_to_string(&p) {
        if let Ok(cfg) = serde_json::from_str::<AppConfig>(&data) {
            return cfg;
        }
    }
    AppConfig::default()
}

fn save_config(cfg: &AppConfig) {
    let p = config_path();
    if let Some(parent) = p.parent() {
        let _ = std::fs::create_dir_all(parent);
    }
    if let Ok(json) = serde_json::to_string_pretty(cfg) {
        let _ = std::fs::write(p, json);
    }
}

static CONFIG: OnceLock<Arc<Mutex<AppConfig>>> = OnceLock::new();
static AUDIO_TX: OnceLock<std::sync::mpsc::Sender<AudioEvent>> = OnceLock::new();
static SHOW_SETTINGS: AtomicBool = AtomicBool::new(false);
static SHOULD_EXIT: AtomicBool = AtomicBool::new(false);

enum AudioEvent {
    Key,
    MouseLeft,
    MouseRight,
}

struct HookState {
    key_down: [bool; 256],
    l_alt: bool,
    r_alt: bool,
    l_win: bool,
    r_win: bool,
    caps: bool,
    alt_consumed: bool,
    last_key_idx: usize,
}

static HOOK_STATE: OnceLock<Mutex<HookState>> = OnceLock::new();
static mut KEY_HOOK: HHOOK = std::ptr::null_mut();
static mut MOUSE_HOOK: HHOOK = std::ptr::null_mut();

fn send_key(vk: u32, key_up: bool) {
    unsafe {
        let scan = MapVirtualKeyW(vk, MAPVK_VK_TO_VSC) as u8;
        let mut flags = if key_up { KEYEVENTF_KEYUP } else { 0 };
        if vk == VK_LWIN || vk == VK_RWIN || vk == VK_RMENU {
            flags |= KEYEVENTF_EXTENDEDKEY;
        }
        keybd_event(vk as u8, scan, flags, 0);
    }
}

fn is_ctrl_active(caps: bool) -> bool {
    caps || unsafe { (GetAsyncKeyState(VK_CONTROL) as u16 & 0x8000) != 0 }
}

fn is_alt_active(l_alt: bool, r_alt: bool) -> bool {
    l_alt || r_alt || unsafe { (GetAsyncKeyState(VK_MENU) as u16 & 0x8000) != 0 }
}

fn is_shift_active() -> bool {
    unsafe { (GetAsyncKeyState(VK_SHIFT) as u16 & 0x8000) != 0 }
}

fn play_audio(ev: AudioEvent) {
    if let Some(tx) = AUDIO_TX.get() {
        let _ = tx.send(ev);
    }
}

unsafe extern "system" fn keyboard_proc(n_code: i32, w_param: WPARAM, l_param: LPARAM) -> LRESULT {
    if n_code >= 0 {
        let kb = &*(l_param as *const KBDLLHOOKSTRUCT);
        if (kb.flags & LLKHF_INJECTED) != 0 {
            return CallNextHookEx(KEY_HOOK, n_code, w_param, l_param);
        }

        let msg = w_param as u32;
        let is_down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
        let is_up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
        let vk = kb.vkCode;

        let state_mutex = HOOK_STATE.get_or_init(|| {
            Mutex::new(HookState {
                key_down: [false; 256],
                l_alt: false,
                r_alt: false,
                l_win: false,
                r_win: false,
                caps: false,
                alt_consumed: false,
                last_key_idx: 0,
            })
        });

        let mut st = state_mutex.lock().unwrap();

        // Anti-spam sound on key-down only (no repeat when held)
        if is_down {
            if (vk as usize) < 256 {
                if !st.key_down[vk as usize] {
                    st.key_down[vk as usize] = true;
                    play_audio(AudioEvent::Key);
                }
            } else {
                play_audio(AudioEvent::Key);
            }
        } else if is_up && (vk as usize) < 256 {
            st.key_down[vk as usize] = false;
        }

        let cfg = CONFIG.get().unwrap().lock().unwrap().clone();

        // 1. CapsLock -> Left Ctrl
        if cfg.remap_caps_to_ctrl && vk == VK_CAPITAL {
            if is_down {
                st.caps = true;
                send_key(VK_LCONTROL, false);
                return 1;
            }
            if is_up {
                st.caps = false;
                send_key(VK_LCONTROL, true);
                return 1;
            }
        }

        // Track Win & Alt
        if vk == VK_LWIN {
            if is_down { st.l_win = true; }
            if is_up { st.l_win = false; }
        } else if vk == VK_RWIN {
            if is_down { st.r_win = true; }
            if is_up { st.r_win = false; }
        }

        if vk == VK_LMENU {
            if is_down { st.l_alt = true; }
            if is_up {
                st.l_alt = false;
                if st.alt_consumed {
                    st.alt_consumed = false;
                    return 1;
                }
            }
        } else if vk == VK_RMENU {
            if is_down { st.r_alt = true; }
            if is_up {
                st.r_alt = false;
                if st.alt_consumed {
                    st.alt_consumed = false;
                    return 1;
                }
            }
        }

        let alt_active = is_alt_active(st.l_alt, st.r_alt);
        let ctrl_active = is_ctrl_active(st.caps);

        // 2. Win + Alt + V -> Win + X
        if cfg.remap_win_alt_v && (st.l_win || st.r_win) && alt_active && vk == VK_V {
            if is_down {
                st.alt_consumed = true;
                thread::spawn(|| {
                    send_key(VK_LMENU, true);
                    send_key(VK_RMENU, true);
                    thread::sleep(Duration::from_millis(25));
                    send_key(VK_LWIN, false);
                    send_key(VK_X, false);
                    thread::sleep(Duration::from_millis(20));
                    send_key(VK_X, true);
                    send_key(VK_LWIN, true);
                });
                return 1;
            }
            if is_up { return 1; }
        }

        // 3. Ctrl + Alt + C/V -> Ctrl + Z / Ctrl + X
        if cfg.remap_ctrl_alt_cv && ctrl_active && alt_active && (vk == VK_C || vk == VK_V) {
            let target = if vk == VK_C { VK_Z } else { VK_X };
            if is_down {
                st.alt_consumed = true;
                thread::spawn(move || {
                    send_key(VK_LMENU, true);
                    send_key(VK_RMENU, true);
                    thread::sleep(Duration::from_millis(25));
                    send_key(VK_LCONTROL, false);
                    send_key(target, false);
                    thread::sleep(Duration::from_millis(20));
                    send_key(target, true);
                });
                return 1;
            }
            if is_up { return 1; }
        }

        // 4. Alt + C -> Z, Alt + V -> X
        if alt_active && ((cfg.remap_alt_c && vk == VK_C) || (cfg.remap_alt_v && vk == VK_V)) {
            let target = if vk == VK_C { VK_Z } else { VK_X };
            if is_down {
                if !st.alt_consumed {
                    send_key(VK_LMENU, true);
                    send_key(VK_RMENU, true);
                    st.alt_consumed = true;
                }
                send_key(target, false);
                return 1;
            }
            if is_up {
                send_key(target, true);
                return 1;
            }
        }

        // 5. Custom Combo Mapping (e.g. Ctrl/Caps + B -> Space, Shift + Tab -> Backspace)
        let shift_active = is_shift_active();
        for rule in &cfg.custom_combos {
            if vk == rule.src_vk {
                let mod_ok = match rule.mod_vk {
                    0 => true,
                    VK_LCONTROL => ctrl_active,
                    VK_LMENU => alt_active,
                    VK_LSHIFT => shift_active,
                    _ => false,
                };
                if mod_ok {
                    if is_down {
                        if rule.mod_vk == VK_LMENU && !st.alt_consumed {
                            send_key(VK_LMENU, true);
                            send_key(VK_RMENU, true);
                            st.alt_consumed = true;
                        } else if rule.mod_vk == VK_LCONTROL {
                            send_key(VK_LCONTROL, true);
                        } else if rule.mod_vk == VK_LSHIFT {
                            send_key(VK_LSHIFT, true);
                            send_key(VK_RSHIFT, true);
                        }
                        send_key(rule.dst_vk, false);
                        return 1;
                    }
                    if is_up {
                        send_key(rule.dst_vk, true);
                        return 1;
                    }
                }
            }
        }

        // 6. Custom 1-to-1 Key Mapping
        if let Some(&target_vk) = cfg.custom_map.get(&vk) {
            if is_down {
                send_key(target_vk, false);
                return 1;
            }
            if is_up {
                send_key(target_vk, true);
                return 1;
            }
        }
    }
    CallNextHookEx(KEY_HOOK, n_code, w_param, l_param)
}

unsafe extern "system" fn mouse_proc(n_code: i32, w_param: WPARAM, l_param: LPARAM) -> LRESULT {
    if n_code >= 0 {
        let msg = w_param as u32;
        if msg == WM_LBUTTONDOWN || msg == WM_MBUTTONDOWN {
            play_audio(AudioEvent::MouseLeft);
        } else if msg == WM_RBUTTONDOWN {
            play_audio(AudioEvent::MouseRight);
        }
    }
    CallNextHookEx(MOUSE_HOOK, n_code, w_param, l_param)
}

fn start_audio_thread(cfg_arc: Arc<Mutex<AppConfig>>) {
    let (tx, rx) = std::sync::mpsc::channel::<AudioEvent>();
    let _ = AUDIO_TX.set(tx);

    thread::spawn(move || {
        let (_stream, stream_handle): (OutputStream, OutputStreamHandle) =
            OutputStream::try_default().expect("Audio output failed");

        let keys: [&[u8]; 4] = [KEY1_WAV, KEY2_WAV, KEY3_WAV, KEY4_WAV];
        let mut idx: usize = 0;

        while let Ok(ev) = rx.recv() {
            let (enabled, vol) = {
                let c = cfg_arc.lock().unwrap();
                (c.sound_enabled, c.volume as f32 / 100.0)
            };
            if !enabled || vol <= 0.0 {
                continue;
            }
            let bytes: &'static [u8] = match ev {
                AudioEvent::Key => {
                    idx = (idx + 1) % 4;
                    keys[idx]
                }
                AudioEvent::MouseLeft => MOUSE_LEFT_WAV,
                AudioEvent::MouseRight => MOUSE_RIGHT_WAV,
            };
            if let Ok(sink) = Sink::try_new(&stream_handle) {
                sink.set_volume(vol);
                if let Ok(dec) = Decoder::new(Cursor::new(bytes)) {
                    sink.append(dec);
                    sink.detach(); // Polyphonic: overlaps smoothly without cutting off!
                }
            }
        }
    });
}

fn start_hook_thread() {
    thread::spawn(|| unsafe {
        let h_mod: HINSTANCE = GetModuleHandleW(std::ptr::null());
        KEY_HOOK = SetWindowsHookExW(WH_KEYBOARD_LL, Some(keyboard_proc), h_mod, 0);
        MOUSE_HOOK = SetWindowsHookExW(WH_MOUSE_LL, Some(mouse_proc), h_mod, 0);

        let mut msg: MSG = std::mem::zeroed();
        while GetMessageW(&mut msg, std::ptr::null_mut(), 0, 0) > 0 {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }

        if !KEY_HOOK.is_null() { UnhookWindowsHookEx(KEY_HOOK); }
        if !MOUSE_HOOK.is_null() { UnhookWindowsHookEx(MOUSE_HOOK); }
    });
}

const KEY_OPTIONS: &[(&str, u32)] = &[
    ("Space", 0x20), ("Enter", 0x0D), ("Backspace", 0x08), ("Esc", 0x1B),
    ("Tab", 0x09), ("Del", 0x2E), ("LCtrl", 0xA2), ("LShift", 0xA0),
    ("RShift", 0xA1), ("LAlt", 0xA4), ("Win", 0x5B),
    ("A", 0x41), ("B", 0x42), ("C", 0x43), ("D", 0x44), ("E", 0x45),
    ("F", 0x46), ("G", 0x47), ("H", 0x48), ("I", 0x49), ("J", 0x4A),
    ("K", 0x4B), ("L", 0x4C), ("M", 0x4D), ("N", 0x4E), ("O", 0x4F),
    ("P", 0x50), ("Q", 0x51), ("R", 0x52), ("S", 0x53), ("T", 0x54),
    ("U", 0x55), ("V", 0x56), ("W", 0x57), ("X", 0x58), ("Y", 0x59), ("Z", 0x5A),
    ("0", 0x30), ("1", 0x31), ("2", 0x32), ("3", 0x33), ("4", 0x34),
    ("5", 0x35), ("6", 0x36), ("7", 0x37), ("8", 0x38), ("9", 0x39),
    ("[", 0xDB), ("]", 0xDD), ("\\", 0xDC), (";", 0xBA), ("'", 0xDE),
    (",", 0xBC), (".", 0xBE), ("/", 0xBF),
    ("Up", 0x26), ("Down", 0x28), ("Left", 0x25), ("Right", 0x27),
    ("F1", 0x70), ("F2", 0x71), ("F3", 0x72), ("F4", 0x73),
    ("F5", 0x74), ("F6", 0x75), ("F7", 0x76), ("F8", 0x77),
    ("F9", 0x78), ("F10", 0x79), ("F11", 0x7A), ("F12", 0x7B),
    ("~", 0xC0), ("-", 0xBD), ("=", 0xBB),
];

const DEAD_KEY_PRESETS: &[&str] = &[
    "Space", "Enter", "Backspace", "Esc", "Del", "'", "Z", "X",
    "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=", "~",
    "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
];

fn key_name(vk: u32) -> String {
    KEY_OPTIONS.iter().find(|&&(_, v)| v == vk).map(|&(n, _)| n.to_string()).unwrap_or_else(|| format!("VK_{:#X}", vk))
}

const MOD_OPTIONS: &[(&str, u32)] = &[
    ("Tanpa", 0),
    ("Ctrl/Caps", VK_LCONTROL),
    ("Alt", VK_LMENU),
    ("Shift", VK_LSHIFT),
];

fn mod_name(vk: u32) -> &'static str {
    MOD_OPTIONS.iter().find(|&&(_, v)| v == vk).map(|&(n, _)| n).unwrap_or("Tanpa")
}

struct SettingsApp {
    cfg: Arc<Mutex<AppConfig>>,
    mod_idx: usize,
    src_idx: usize,
    dst_idx: usize,
}

impl eframe::App for SettingsApp {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        if SHOULD_EXIT.load(Ordering::Relaxed) {
            ctx.send_viewport_cmd(egui::ViewportCommand::Close);
            return;
        }

        egui::CentralPanel::default().show(ctx, |ui| {
            ui.heading("⌨ KeyboardRemap v3.0 (Rust)");
            ui.add_space(6.0);

            let mut cfg = self.cfg.lock().unwrap();
            let mut changed = false;

            ui.group(|ui| {
                ui.label(egui::RichText::new("🔊 Sound FX (Polyphonic Smooth)").strong());
                if ui.checkbox(&mut cfg.sound_enabled, "Aktifkan Efek Suara").changed() {
                    changed = true;
                }
                ui.horizontal(|ui| {
                    ui.label("Volume:");
                    let mut v = cfg.volume;
                    if ui.add(egui::Slider::new(&mut v, 0..=100).suffix("%")).changed() {
                        cfg.volume = v;
                        changed = true;
                    }
                    if ui.button("Test").clicked() {
                        play_audio(AudioEvent::Key);
                    }
                });
            });

            ui.add_space(6.0);

            ui.group(|ui| {
                ui.label(egui::RichText::new("Mapping Bawaan").strong());
                changed |= ui.checkbox(&mut cfg.remap_caps_to_ctrl, "CapsLock -> Ctrl").changed();
                changed |= ui.checkbox(&mut cfg.remap_alt_c, "Alt + C -> Z").changed();
                changed |= ui.checkbox(&mut cfg.remap_alt_v, "Alt + V -> X").changed();
                changed |= ui.checkbox(&mut cfg.remap_ctrl_alt_cv, "CapsLock + Alt + C/V -> Ctrl+Z / Ctrl+X").changed();
                changed |= ui.checkbox(&mut cfg.remap_win_alt_v, "Win + Alt + V -> Win + X").changed();
            });

            ui.add_space(6.0);

            ui.group(|ui| {
                ui.label(egui::RichText::new("Custom Mapping Tombol (Atur Sendiri)").strong());
                ui.columns(2, |cols| {
                    // Kolom Kiri: Pilih kombo [Modifier] + [Tombol] -> [Jadi]
                    cols[0].label(egui::RichText::new("Kombo: [Modifier] + [Tombol] -> [Jadi]:").small().color(egui::Color32::LIGHT_GRAY));
                    cols[0].horizontal(|ui| {
                        egui::ComboBox::from_id_salt("mod_key")
                            .selected_text(MOD_OPTIONS[self.mod_idx].0)
                            .width(72.0)
                            .show_ui(ui, |ui| {
                                for (i, (name, _)) in MOD_OPTIONS.iter().enumerate() {
                                    ui.selectable_value(&mut self.mod_idx, i, *name);
                                }
                            });
                        ui.label("+");
                        egui::ComboBox::from_id_salt("src_key")
                            .selected_text(KEY_OPTIONS[self.src_idx].0)
                            .width(65.0)
                            .show_ui(ui, |ui| {
                                for (i, (name, _)) in KEY_OPTIONS.iter().enumerate() {
                                    ui.selectable_value(&mut self.src_idx, i, *name);
                                }
                            });
                        ui.label("->");
                        egui::ComboBox::from_id_salt("dst_key")
                            .selected_text(KEY_OPTIONS[self.dst_idx].0)
                            .width(72.0)
                            .show_ui(ui, |ui| {
                                for (i, (name, _)) in KEY_OPTIONS.iter().enumerate() {
                                    ui.selectable_value(&mut self.dst_idx, i, *name);
                                }
                            });
                    });
                    if cols[0].button("+ Tambah Kombo").clicked() {
                        let m_vk = MOD_OPTIONS[self.mod_idx].1;
                        let s_vk = KEY_OPTIONS[self.src_idx].1;
                        let d_vk = KEY_OPTIONS[self.dst_idx].1;
                        if m_vk != 0 || s_vk != d_vk {
                            let rule = CustomComboRule { mod_vk: m_vk, src_vk: s_vk, dst_vk: d_vk };
                            if !cfg.custom_combos.contains(&rule) {
                                cfg.custom_combos.push(rule);
                                changed = true;
                            }
                        }
                    }
                    cols[0].add_space(4.0);
                    let mut remove_combo_idx: Option<usize> = None;
                    let mut to_remove_1to1: Option<u32> = None;
                    egui::ScrollArea::vertical().id_salt("active_map_scroll").max_height(110.0).show(&mut cols[0], |ui| {
                        for (idx, rule) in cfg.custom_combos.iter().enumerate() {
                            ui.horizontal(|ui| {
                                let label = if rule.mod_vk == 0 {
                                    format!("[{}] -> [{}]", key_name(rule.src_vk), key_name(rule.dst_vk))
                                } else {
                                    format!("[{} + {}] -> [{}]", mod_name(rule.mod_vk), key_name(rule.src_vk), key_name(rule.dst_vk))
                                };
                                ui.label(label);
                                if ui.small_button("Hapus").clicked() {
                                    remove_combo_idx = Some(idx);
                                }
                            });
                        }
                        let mut entries: Vec<(u32, u32)> = cfg.custom_map.iter().map(|(&k, &v)| (k, v)).collect();
                        entries.sort_by_key(|x| x.0);
                        for (s, d) in entries {
                            ui.horizontal(|ui| {
                                ui.label(format!("[{}] -> [{}]", key_name(s), key_name(d)));
                                if ui.small_button("Hapus").clicked() {
                                    to_remove_1to1 = Some(s);
                                }
                            });
                        }
                    });
                    if let Some(idx) = remove_combo_idx {
                        cfg.custom_combos.remove(idx);
                        changed = true;
                    }
                    if let Some(k) = to_remove_1to1 {
                        cfg.custom_map.remove(&k);
                        changed = true;
                    }

                    // Kolom Kanan: List korban tombol mati (klik untuk pilih tujuan)
                    cols[1].label(egui::RichText::new("Korban Tombol Mati (Klik):").small().color(egui::Color32::from_rgb(248, 113, 113)));
                    egui::ScrollArea::vertical().id_salt("dead_keys_scroll").max_height(155.0).show(&mut cols[1], |ui| {
                        for &dead_name in DEAD_KEY_PRESETS {
                            if let Some(idx) = KEY_OPTIONS.iter().position(|&(n, _)| n == dead_name) {
                                let selected = self.dst_idx == idx;
                                if ui.selectable_label(selected, dead_name).clicked() {
                                    self.dst_idx = idx;
                                }
                            }
                        }
                    });
                });
            });

            if changed {
                save_config(&cfg);
            }
        });
    }
}

fn load_tray_icon() -> TrayIconImg {
    let img = image::load_from_memory(LOGO_PNG)
        .expect("Failed to load logo.png")
        .resize_exact(32, 32, image::imageops::FilterType::Lanczos3)
        .to_rgba8();
    let (w, h) = img.dimensions();
    TrayIconImg::from_rgba(img.into_raw(), w, h).unwrap()
}

fn main() {
    let cfg = Arc::new(Mutex::new(load_config()));
    let _ = CONFIG.set(cfg.clone());

    start_audio_thread(cfg.clone());
    start_hook_thread();

    let tray_menu = Menu::new();
    let item_settings = MenuItem::new("⚙ Pengaturan & Custom...", true, None);
    let item_sound = MenuItem::new("🔊 Toggle Sound ON/OFF", true, None);
    let item_exit = MenuItem::new("Matikan Remap (Exit)", true, None);
    let _ = tray_menu.append(&item_settings);
    let _ = tray_menu.append(&item_sound);
    let _ = tray_menu.append(&PredefinedMenuItem::separator());
    let _ = tray_menu.append(&item_exit);

    let _tray = TrayIconBuilder::new()
        .with_menu(Box::new(tray_menu))
        .with_tooltip("KeyboardRemap v3.0 (Rust)")
        .with_icon(load_tray_icon())
        .build()
        .unwrap();

    let id_settings = item_settings.id().clone();
    let id_sound = item_sound.id().clone();
    let id_exit = item_exit.id().clone();

    loop {
        if SHOULD_EXIT.load(Ordering::Relaxed) {
            break;
        }
        unsafe {
            let mut msg: MSG = std::mem::zeroed();
            while PeekMessageW(&mut msg, std::ptr::null_mut(), 0, 0, PM_REMOVE) != 0 {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }
        while let Ok(ev) = MenuEvent::receiver().try_recv() {
            if ev.id == id_settings {
                SHOW_SETTINGS.store(true, Ordering::Relaxed);
            } else if ev.id == id_sound {
                let mut c = cfg.lock().unwrap();
                c.sound_enabled = !c.sound_enabled;
                save_config(&c);
            } else if ev.id == id_exit {
                SHOULD_EXIT.store(true, Ordering::Relaxed);
            }
        }
        while let Ok(ev) = TrayIconEvent::receiver().try_recv() {
            if let TrayIconEvent::DoubleClick { button: MouseButton::Left, .. }
            | TrayIconEvent::Click { button: MouseButton::Left, button_state: MouseButtonState::Up, .. } = ev
            {
                SHOW_SETTINGS.store(true, Ordering::Relaxed);
            }
        }

        if SHOW_SETTINGS.swap(false, Ordering::Relaxed) {
            let opts = eframe::NativeOptions {
                viewport: egui::ViewportBuilder::default()
                    .with_inner_size([560.0, 500.0])
                    .with_resizable(false),
                ..Default::default()
            };
            let cfg_clone = cfg.clone();
            let _ = eframe::run_native(
                "KeyboardRemap v3.0 — Pengaturan",
                opts,
                Box::new(move |_cc| Ok(Box::new(SettingsApp { cfg: cfg_clone, mod_idx: 1, src_idx: 12, dst_idx: 0 }))),
            );
        }

        thread::sleep(Duration::from_millis(50));
    }
}
