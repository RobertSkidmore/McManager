// McManager desktop app: the web UI plus a few native helpers.
// - talks to the local background service (mcmanager-host) on 127.0.0.1:47800 with its token
// - installs that service (Windows asks for permission once)
// - Microsoft sign-in (browser + loopback, PKCE) and Minecraft name lookup
use base64::{engine::general_purpose::URL_SAFE_NO_PAD, engine::general_purpose::STANDARD, Engine};
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use std::path::PathBuf;
use std::time::Duration;
use tauri::Manager;
use tokio::io::{AsyncReadExt, AsyncWriteExt};

const HOST: &str = "http://127.0.0.1:47800";

fn http() -> reqwest::Client {
    reqwest::Client::builder()
        .user_agent("McManager/1.0")
        .timeout(Duration::from_secs(60))
        .build()
        .unwrap()
}

fn data_dir() -> PathBuf {
    if let Ok(d) = std::env::var("MCM_DATA") {
        return PathBuf::from(d);
    }
    #[cfg(windows)]
    {
        PathBuf::from(std::env::var("ProgramData").unwrap_or_else(|_| "C:\\ProgramData".into())).join("McManager")
    }
    #[cfg(not(windows))]
    {
        let base = std::env::var("XDG_DATA_HOME").map(PathBuf::from).unwrap_or_else(|_| {
            PathBuf::from(std::env::var("HOME").unwrap_or_default()).join(".local").join("share")
        });
        base.join("mcmanager")
    }
}

fn token() -> Option<String> {
    std::fs::read_to_string(data_dir().join("token.txt")).ok().map(|s| s.trim().to_string())
}

/* ---------- background service ---------- */

/// True when the installed service (in the data folder's bin) differs from the one bundled with this app,
/// so a newer app replaces an older service. Compares size and modified time (install copies keep both).
fn host_outdated(app: &tauri::AppHandle) -> bool {
    let names: &[&str] = if cfg!(windows) { &["mcmanager-host.exe", "mcmanager-agent.exe"] } else { &["mcmanager-host", "mcmanager-agent"] };
    for n in names {
        let Ok(bundled) = app.path().resolve(format!("host/{n}"), tauri::path::BaseDirectory::Resource) else { continue };
        let Ok(b) = std::fs::metadata(&bundled) else { continue };
        let Ok(i) = std::fs::metadata(data_dir().join("bin").join(n)) else { return true };
        if b.len() != i.len() { return true; }
        // Same size and time is the quick yes; if the installer didn't keep the time, compare the bytes.
        if b.modified().ok() != i.modified().ok() && std::fs::read(&bundled).ok() != std::fs::read(data_dir().join("bin").join(n)).ok() { return true; }
    }
    false
}

#[tauri::command]
async fn host_status(app: tauri::AppHandle) -> Value {
    let ok = http().get(format!("{HOST}/api/health")).timeout(Duration::from_secs(3)).send().await.map(|r| r.status().is_success()).unwrap_or(false);
    json!({ "running": ok, "tokenReadable": token().is_some(), "outdated": ok && host_outdated(&app) })
}

#[tauri::command]
async fn host_api(method: String, path: String, body: Option<Value>) -> Result<Value, String> {
    let tok = token().ok_or("McManager isn't set up on this PC yet")?;
    let url = format!("{HOST}{path}");
    let c = http();
    let req = match method.as_str() {
        "GET" => c.get(&url),
        "POST" => c.post(&url).json(&body.unwrap_or(json!({}))),
        "PUT" => c.put(&url).json(&body.unwrap_or(json!({}))),
        "DELETE" => c.delete(&url),
        _ => return Err("bad method".into()),
    };
    let r = req.header("X-McManager-Token", tok).send().await.map_err(|e| format!("Can't reach McManager on this PC: {e}"))?;
    let status = r.status();
    let text = r.text().await.unwrap_or_default();
    // Most routes answer JSON; logs and crash reports are plain text.
    let v: Value = serde_json::from_str(&text).unwrap_or_else(|_| if text.is_empty() { Value::Null } else { Value::String(text.clone()) });
    if status.is_success() {
        Ok(v)
    } else {
        Err(v.get("error").and_then(|e| e.as_str()).map(String::from).unwrap_or_else(|| format!("{status} {text}")))
    }
}

/// Copies the bundled service and registers it to start with the PC. Windows shows one permission prompt.
#[tauri::command]
async fn host_install(app: tauri::AppHandle) -> Result<(), String> {
    let name = if cfg!(windows) { "host/mcmanager-host.exe" } else { "host/mcmanager-host" };
    let exe = app
        .path()
        .resolve(name, tauri::path::BaseDirectory::Resource)
        .map_err(|e| e.to_string())?;
    if !exe.exists() {
        return Err(format!("The McManager service is missing from this install ({})", exe.display()));
    }
    let exe_s = exe.to_string_lossy().to_string();
    let result = tauri::async_runtime::spawn_blocking(move || -> Result<(), String> {
        #[cfg(windows)]
        {
            use std::os::windows::process::CommandExt;
            let ps = format!(
                "$p = Start-Process -FilePath '{}' -ArgumentList 'install' -Verb RunAs -Wait -PassThru -WindowStyle Hidden; exit $p.ExitCode",
                exe_s.replace('\'', "''")
            );
            let out = std::process::Command::new("powershell")
                .args(["-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", &ps])
                .creation_flags(0x08000000) // no console window
                .output()
                .map_err(|e| e.to_string())?;
            if !out.status.success() {
                let err = String::from_utf8_lossy(&out.stderr);
                if err.contains("canceled") || err.contains("cancelled") {
                    return Err("Windows permission was declined. McManager needs it once to run in the background".into());
                }
                return Err(format!("Install failed ({}). {}", out.status, err.trim()));
            }
            Ok(())
        }
        #[cfg(not(windows))]
        {
            let out = std::process::Command::new(&exe_s).arg("install").output().map_err(|e| e.to_string())?;
            if !out.status.success() {
                return Err(format!("Install failed: {}", String::from_utf8_lossy(&out.stderr).trim()));
            }
            Ok(())
        }
    })
    .await
    .map_err(|e| e.to_string())?;
    result?;
    // Wait for it to answer.
    for _ in 0..60 {
        if http().get(format!("{HOST}/api/health")).timeout(Duration::from_secs(2)).send().await.map(|r| r.status().is_success()).unwrap_or(false)
            && token().is_some()
        {
            return Ok(());
        }
        tokio::time::sleep(Duration::from_millis(500)).await;
    }
    Err("McManager was installed but didn't start. Check the log in ProgramData\\McManager\\logs".into())
}

/* ---------- Minecraft name lookup ---------- */

/// Looks a Java name up at Mojang. Returns the exact name, UUID and the skin image (data URL) for drawing the face.
#[tauri::command]
async fn mc_profile(name: String) -> Result<Value, String> {
    let c = http();
    let r = c
        .get(format!("https://api.mojang.com/users/profiles/minecraft/{}", urlencode(&name)))
        .send()
        .await
        .map_err(|e| format!("Couldn't reach Mojang: {e}"))?;
    if r.status().as_u16() == 404 || r.status().as_u16() == 204 {
        return Err("NOT_FOUND".into());
    }
    if !r.status().is_success() {
        return Err(format!("Mojang answered {}", r.status()));
    }
    let p: Value = r.json().await.map_err(|e| e.to_string())?;
    let id = p["id"].as_str().unwrap_or_default().to_string();
    let exact = p["name"].as_str().unwrap_or(&name).to_string();
    let mut skin: Option<String> = None;
    let mut slim = false;
    if let Ok(r) = c.get(format!("https://sessionserver.mojang.com/session/minecraft/profile/{id}")).send().await {
        if let Ok(s) = r.json::<Value>().await {
            if let Some(b64) = s["properties"].as_array().and_then(|a| a.iter().find(|x| x["name"] == "textures")).and_then(|x| x["value"].as_str()) {
                if let Ok(raw) = STANDARD.decode(b64) {
                    if let Ok(tex) = serde_json::from_slice::<Value>(&raw) {
                        slim = tex["textures"]["SKIN"]["metadata"]["model"].as_str() == Some("slim");
                        if let Some(url) = tex["textures"]["SKIN"]["url"].as_str() {
                            let url = url.replace("http://", "https://");
                            if let Ok(img) = c.get(url).send().await {
                                if let Ok(bytes) = img.bytes().await {
                                    skin = Some(format!("data:image/png;base64,{}", STANDARD.encode(bytes)));
                                }
                            }
                        }
                    }
                }
            }
        }
    }
    Ok(json!({ "id": id, "name": exact, "skin": skin, "slim": slim }))
}

fn urlencode(s: &str) -> String {
    url::form_urlencoded::byte_serialize(s.as_bytes()).collect()
}

/* ---------- Microsoft sign-in ---------- */

fn ms_client_id(app: &tauri::AppHandle) -> Option<String> {
    if let Some(id) = option_env!("MCM_MS_CLIENT_ID") {
        if !id.is_empty() {
            return Some(id.to_string());
        }
    }
    let f = app.path().app_config_dir().ok()?.join("ms-client-id.txt");
    std::fs::read_to_string(f).ok().map(|s| s.trim().to_string()).filter(|s| !s.is_empty())
}

/// Opens the browser at Microsoft's sign-in page and waits for it to come back to a local address.
/// Only reads who you are (email and name) from the ID token; McManager never sees the password.
#[tauri::command]
async fn ms_sign_in(app: tauri::AppHandle) -> Result<Value, String> {
    let client_id = ms_client_id(&app).ok_or("NOT_CONFIGURED")?;
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.map_err(|e| e.to_string())?;
    let port = listener.local_addr().map_err(|e| e.to_string())?.port();
    let redirect = format!("http://localhost:{port}");
    let verifier: String = {
        use rand::Rng;
        let bytes: Vec<u8> = (0..32).map(|_| rand::thread_rng().gen()).collect();
        URL_SAFE_NO_PAD.encode(bytes)
    };
    let challenge = URL_SAFE_NO_PAD.encode(Sha256::digest(verifier.as_bytes()));
    let state: String = URL_SAFE_NO_PAD.encode(rand::random::<[u8; 12]>());
    let auth = format!(
        "https://login.microsoftonline.com/consumers/oauth2/v2.0/authorize?client_id={}&response_type=code&redirect_uri={}&response_mode=query&scope={}&state={}&code_challenge={}&code_challenge_method=S256&prompt=select_account",
        client_id, urlencode(&redirect), urlencode("openid profile email"), state, challenge
    );
    tauri_plugin_opener::open_url(&auth, None::<&str>).map_err(|e| e.to_string())?;

    let accept = async {
        loop {
            let (mut sock, _) = listener.accept().await.map_err(|e| e.to_string())?;
            let mut buf = vec![0u8; 8192];
            let n = sock.read(&mut buf).await.unwrap_or(0);
            let req = String::from_utf8_lossy(&buf[..n]).to_string();
            let path = req.split_whitespace().nth(1).unwrap_or("/").to_string();
            let u = url::Url::parse(&format!("http://localhost{path}")).map_err(|e| e.to_string())?;
            let q: std::collections::HashMap<_, _> = u.query_pairs().into_owned().collect();
            if q.get("code").is_none() && q.get("error").is_none() {
                let _ = sock.write_all(b"HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n\r\n").await;
                continue;
            }
            let ok = q.get("code").is_some() && q.get("state").map(|s| s == &state).unwrap_or(false);
            let page = if ok {
                "<html><body style='font-family:sans-serif;text-align:center;padding-top:20vh'><h2>You're signed in</h2><p>Go back to McManager. You can close this tab.</p></body></html>"
            } else {
                "<html><body style='font-family:sans-serif;text-align:center;padding-top:20vh'><h2>Sign-in didn't finish</h2><p>Go back to McManager and try again.</p></body></html>"
            };
            let resp = format!("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{}", page.len(), page);
            let _ = sock.write_all(resp.as_bytes()).await;
            if !ok {
                return Err(q.get("error_description").cloned().unwrap_or_else(|| "Sign-in was cancelled".into()));
            }
            return Ok::<String, String>(q["code"].clone());
        }
    };
    let code = tokio::time::timeout(Duration::from_secs(300), accept).await.map_err(|_| "Sign-in timed out".to_string())??;

    let tok: Value = http()
        .post("https://login.microsoftonline.com/consumers/oauth2/v2.0/token")
        .form(&[
            ("client_id", client_id.as_str()),
            ("grant_type", "authorization_code"),
            ("code", code.as_str()),
            ("redirect_uri", redirect.as_str()),
            ("code_verifier", verifier.as_str()),
            ("scope", "openid profile email"),
        ])
        .send()
        .await
        .map_err(|e| e.to_string())?
        .json()
        .await
        .map_err(|e| e.to_string())?;
    let id_token = tok["id_token"].as_str().ok_or_else(|| tok["error_description"].as_str().unwrap_or("No ID token").to_string())?;
    let payload = id_token.split('.').nth(1).ok_or("Bad ID token")?;
    let claims: Value = serde_json::from_slice(&URL_SAFE_NO_PAD.decode(payload.trim_end_matches('=')).map_err(|e| e.to_string())?).map_err(|e| e.to_string())?;
    let email = claims["email"].as_str().or(claims["preferred_username"].as_str()).unwrap_or_default();
    Ok(json!({ "email": email, "name": claims["name"], "sub": claims["sub"] }))
}

#[tauri::command]
fn ms_configured(app: tauri::AppHandle) -> bool {
    ms_client_id(&app).is_some()
}

/// Lets the person choose a folder (a server or world to bring in).
#[tauri::command]
async fn pick_folder(app: tauri::AppHandle) -> Option<String> {
    use tauri_plugin_dialog::DialogExt;
    let (tx, rx) = tokio::sync::oneshot::channel();
    app.dialog().file().set_title("Choose the server or world folder").pick_folder(move |f| {
        let _ = tx.send(f.and_then(|p| p.into_path().ok()).map(|p| p.to_string_lossy().to_string()));
    });
    rx.await.ok().flatten()
}

/// Single-player worlds of the person using this app: the Minecraft Launcher, Modrinth, CurseForge, Prism and MultiMC.
#[tauri::command]
fn local_worlds() -> Vec<Value> {
    let mut roots: Vec<(PathBuf, &str)> = vec![];
    let home = std::env::var("USERPROFILE").or_else(|_| std::env::var("HOME")).map(PathBuf::from).unwrap_or_default();
    #[cfg(windows)]
    let appdata = std::env::var("APPDATA").map(PathBuf::from).unwrap_or_else(|_| home.join("AppData").join("Roaming"));
    #[cfg(not(windows))]
    let appdata = std::env::var("XDG_DATA_HOME").map(PathBuf::from).unwrap_or_else(|_| home.join(".local").join("share"));
    #[cfg(windows)]
    roots.push((appdata.join(".minecraft").join("saves"), "Minecraft Launcher"));
    #[cfg(not(windows))]
    roots.push((home.join(".minecraft").join("saves"), "Minecraft Launcher"));
    let each = |dir: PathBuf, sub: &[&str]| -> Vec<PathBuf> {
        std::fs::read_dir(&dir).map(|r| r.flatten().map(|e| sub.iter().fold(e.path(), |p, s| p.join(s))).collect()).unwrap_or_default()
    };
    for p in each(appdata.join("ModrinthApp").join("profiles"), &["saves"]) { roots.push((p, "Modrinth")); }
    for p in each(appdata.join("com.modrinth.theseus").join("profiles"), &["saves"]) { roots.push((p, "Modrinth")); }
    for p in each(home.join("curseforge").join("minecraft").join("Instances"), &["saves"]) { roots.push((p, "CurseForge")); }
    for launcher in ["PrismLauncher", "MultiMC"] {
        for inst in each(appdata.join(launcher).join("instances"), &[]) {
            roots.push((inst.join(".minecraft").join("saves"), if launcher == "MultiMC" { "MultiMC" } else { "Prism" }));
            roots.push((inst.join("minecraft").join("saves"), if launcher == "MultiMC" { "MultiMC" } else { "Prism" }));
        }
    }
    let mut out = vec![];
    for (dir, launcher) in roots {
        let Ok(rd) = std::fs::read_dir(&dir) else { continue };
        for e in rd.flatten() {
            let level = e.path().join("level.dat");
            let Ok(meta) = std::fs::metadata(&level) else { continue };
            let modified = meta.modified().ok().and_then(|t| t.duration_since(std::time::UNIX_EPOCH).ok()).map(|d| d.as_millis() as u64).unwrap_or(0);
            let instance = dir.parent().and_then(|p| if launcher == "Minecraft Launcher" { None } else { p.file_name() }).map(|n| n.to_string_lossy().to_string());
            let instance = match (launcher, instance) { ("Prism" | "MultiMC", _) => dir.parent().and_then(|p| p.parent()).and_then(|p| p.file_name()).map(|n| n.to_string_lossy().to_string()), (_, i) => i };
            out.push(json!({
                "path": e.path().to_string_lossy(),
                "name": e.file_name().to_string_lossy(),
                "launcher": match instance { Some(i) => format!("{launcher} · {i}"), None => launcher.to_string() },
                "modified": modified,
            }));
        }
    }
    out.sort_by(|a, b| b["modified"].as_u64().cmp(&a["modified"].as_u64()));
    out
}

/// A friend's host link clicked in the browser (mcmanager://host/...), waiting for the page to pick it up.
static PENDING_LINK: std::sync::Mutex<Option<String>> = std::sync::Mutex::new(None);

fn got_link(app: &tauri::AppHandle, urls: Vec<String>) {
    use tauri::{Emitter, Manager};
    let Some(u) = urls.into_iter().find(|u| u.starts_with("mcmanager://")) else { return };
    *PENDING_LINK.lock().unwrap() = Some(u);
    if let Some(w) = app.get_webview_window("main") { let _ = w.unminimize(); let _ = w.show(); let _ = w.set_focus(); }
    let _ = app.emit("mcm-link", ());
}

/// The page asks for (and clears) the last host link that opened McManager.
#[tauri::command]
fn take_link() -> Option<String> { PENDING_LINK.lock().unwrap().take() }

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    tauri::Builder::default()
        // One McManager at a time: a link clicked while it's open goes to the open window.
        .plugin(tauri_plugin_single_instance::init(|app, _argv, _cwd| {
            use tauri::Manager;
            if let Some(w) = app.get_webview_window("main") { let _ = w.unminimize(); let _ = w.show(); let _ = w.set_focus(); }
        }))
        .plugin(tauri_plugin_deep_link::init())
        .setup(|app| {
            use tauri_plugin_deep_link::DeepLinkExt;
            #[cfg(any(windows, target_os = "linux"))]
            { let _ = app.deep_link().register_all(); }
            let handle = app.handle().clone();
            if let Ok(Some(urls)) = app.deep_link().get_current() { got_link(&handle, urls.into_iter().map(|u| u.to_string()).collect()); }
            let h2 = handle.clone();
            app.deep_link().on_open_url(move |e| got_link(&h2, e.urls().into_iter().map(|u| u.to_string()).collect()));
            Ok(())
        })
        .plugin(tauri_plugin_opener::init())
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_notification::init())
        .invoke_handler(tauri::generate_handler![host_status, host_api, host_install, mc_profile, ms_sign_in, ms_configured, pick_folder, local_worlds, take_link])
        .run(tauri::generate_context!())
        .expect("error while running McManager");
}
