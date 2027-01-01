# SideMon Changelog

This file is the source for GitHub release notes. Keep it updated as changes land; each version section becomes the release body when that version ships.

## 4.6.5 (released 2027-01-01)

- New: Quiet mode (Settings > Monitors > CPU). For desktops with a loud CPU cooler: at night, when you've stepped away, SideMon switches to a copy of your power plan that caps the CPU (60% by default) and turns off turbo, so the fans slow down while downloads, renders and AI jobs keep running slower. Your previous plan (Balanced, High/Ultimate Performance or a custom one) and Windows power mode come back within seconds of any keyboard or mouse input, when the quiet hours end, or when a game goes fullscreen. Adjustable hours, idle time, CPU limit and turbo; a tray-menu switch; a "Try it for 1 minute" button. Off by default; your own power plans are never edited, and an interrupted session is undone at the next start.
- Devices: a Bluetooth Xbox controller no longer shows up twice (once by name and once as an unnamed "HID-compliant game controller"); both readings are now recognised as the same controller.
- Devices: controllers that only report a rough battery level (every Xbox controller through Windows.Gaming.Input) now show it as a rough level (~) instead of a false exact percentage.
- Devices: when a device's battery readings contradict each other (for example a third-party Xbox battery pack: Windows says 100% while the controller says critical), the row shows "Level unknown" with no bar and no low-battery alert instead of a wrong number.

## 4.6.4 (released 2026-12-14)

- New colour picker: clicking a colour swatch in Settings opens a modern picker right under it (colour square, hue slider, hex and RGB boxes, preset colours and your recent colours) instead of the old Windows colour dialog. Colours preview live; Cancel or Esc puts the original back.
- AI Usage: removed the "Show hardware names" option. It did nothing there: the service name is always shown.
- Monitor settings now name things for what they show: "Show processor name", "Show graphics card name", "Show adapter names", "Show battery name" and so on instead of a generic "Show hardware names".
- Clearer option names: "Download speed alert" and "Upload speed alert" (were Bandwidth in/out alert), "Show fan speed in RPM", "Show sign-in button", "Temperature alert (°)".

## 4.6.3 (released 2026-12-14)

- WacOS: the sidebar no longer disappears behind WacOS's desktop. SideMon now recognises it as the desktop and sits on top of it, still below your app windows.
- Fixed the clock sometimes freezing. The clock now keeps running while SideMon is paused (fullscreen app, locked screen, display off), and it no longer waits for an idle moment to tick.
- Fixed SideMon sometimes staying paused (frozen values) after a fullscreen app: it now checks the app is really fullscreen on its screen, and resumes by itself within 2 seconds once it is gone.

## 4.6.2 (released 2026-12-13)

- Modern theme: the plan name next to an AI service (Pro, Max, Team) now lines up with the service name.
- Antigravity: signing in again is picked up straight away (SideMon now also watches the newer Antigravity sign-in).
- Antigravity usage now uses agy's documented `agy usage --json` command: it answers in a few seconds instead of timing out, never starts a CLI update and never opens a login page.
- New AI usage providers: z.ai (GLM Coding Plan), Kimi Code, MiniMax and OpenRouter (key spending cap and credit balance). Add your API key in Settings > Monitors > AI Usage > Advanced > Custom path, or set Z_AI_API_KEY, KIMI_CODE_API_KEY, MINIMAX_API_KEY or OPENROUTER_API_KEY.
- Gemini CLI: shows Pro, Flash and Flash Lite quota from Google's quota service using the Gemini CLI sign-in, renewing the session in memory when it expires (Google no longer serves this for personal AI Pro/Ultra accounts; Standard and Enterprise work).
- Claude Code and Codex signed in inside WSL are now found too (only looked up while WSL is already running, so SideMon never starts it).
- Logos for z.ai, Kimi, MiniMax and OpenRouter next to their names.

## 4.6.1 (released 2026-12-05)

- Modern theme: fixed an AI usage bar staying full and red after the limit reset to 0%.
- Dark mode: fixed black text in the AI usage settings and other settings panels.
- Settings > Monitors: drag monitors to change their order (Alt+Up/Down with the keyboard).
- Graphs now live inside the sidebar: turn on a small history graph for any monitor (Settings > Monitors > Show graph). The separate graph window is gone.
- Fans now show a bar like other monitors (relative to the fastest speed seen), with an optional graph.
- Show desktop (Win+D or the taskbar corner) no longer hides SideMon: it stays on the desktop like part of the wallpaper.
- RAM: Clock and Voltage now show (from your memory's configured speed and voltage when no live sensor exists), so every RAM toggle has a visible effect.
- Settings > Monitors: the Show graph switch is now the last item in each monitor's settings.
- RAM: turning on an individual memory stick now shows its temperature and size (temperature needs a stick with a sensor, such as DDR5, and admin rights).
- Fans: the long motherboard model name is no longer shown as the Fans headline unless Show hardware names is on.
- Startup: fixed SideMon sometimes loading after a reboot without showing the sidebar or opening its tray menu. Game-controller setup no longer runs on the UI thread, and if startup ever freezes SideMon now restarts itself automatically.

## 4.6.0 (released 2026-11-30)

- **New Modern theme, matching the website:** cleaner cards with section headlines, slim colour-coded bars, compact AI usage with reset countdowns, and four styles (Frosted glass, Solid, Transparent, Light). Existing users keep the Classic look until they switch in Settings > Layout.
- Modern theme: every AI limit (5-hour, weekly, per model) shows its own percentage and reset time, with a full-width bar underneath like Classic.
- Modern theme: sharper text when the sidebar is scaled up.
- Text shadow can be turned on or off (Settings > Layout).
- Sections with nothing to show are hidden: no empty Devices or AI usage header when no device is connected or no AI service is signed in. They appear automatically when something connects.
- More date formats: day-first, month-first and year-first orders, your Windows regional format, or a custom format.
- Network: each adapter is now clearly separated, and each adapter can show its own set of readings (for example everything for Ethernet, only the IP for others).
- Modern theme: the coloured card accent can be on the left, on the right, a full outline around each card, or off.
- No more loading bar: the sidebar appears instantly with your last layout and fades in live readings. Applying settings now swaps smoothly, and appearance changes apply instantly without reloading.
- Lighter in the background: over 50% lower working-set memory and ~34% lower CPU use while SideMon runs, and nothing polls while the sidebar is hidden, paused, locked, asleep, or the screen is off.
- Settings > Layout reorganised: pick Classic or Modern first, then only the options for that theme are shown, with no contradicting switches.
- New: frosted glass can be applied to each card only, so the desktop shows between cards.
- Dark mode for Settings, dialogs, the tray menu and the installer (follows Windows, or choose Light or Dark).
- Installer: always installs to Program Files\SideMon, and moves installs out of unusual folders such as Temp.

## 4.5.9 (released 2026-11-29)

- **New Devices monitor:** shows the battery level of Bluetooth and wireless devices such as game controllers (Xbox, PlayStation and others), headphones, mice and keyboards. When a device with a battery connects for the first time, SideMon asks whether to show it. Off by default; low-battery alert included.
- Background opacity can now go down to 0.00 for a fully transparent background (text and readings stay visible; with Acrylic only the blur remains).

## 4.5.8 (released 2026-11-27)

- **Faster tray menu and Settings:** sensor updates no longer crowd out mouse and keyboard input, and Settings no longer re-scans hardware every time it opens or after Apply.
- Updated the hardware sensor library (LibreHardwareMonitor 0.9.7) for newer CPUs, GPUs and laptops.
- New: Settings > About > Send hardware report. Sends (after you review it) the list of sensors your PC exposes, without serial numbers or network details, so missing CPU, GPU and fan readings can be supported on more machines. Can also be saved to a file.

## 4.5.7 (released 2026-11-21)

- **New Fans monitor:** lists every fan and pump connected to the motherboard with its speed in RPM; rename, reorder or hide each fan, optionally hide stopped fans and show control %. Off by default; needs SideMon running as administrator.
- **AI usage survives restarts and recovers quickly.** AI usage now appears straight away after a restart: the last known values are kept on disk (numbers only, no account details) and shown dimmed with their age until the first fresh reading arrives. If the first reading after start-up fails, SideMon retries within seconds instead of waiting five minutes.
- **Claude Code usage stays current:** when Anthropic's usage endpoint is busy SideMon reads the same numbers from the rate-limit headers of a tiny request (like Claude Code itself), instead of showing old values.
- **Show signed-in account for AI providers.** In Settings > Monitors > AI Usage, each provider card now has a **Show account** switch (off by default) and displays "Signed in as ..." when detected. When turned on, a dim single line under the provider name on the sidebar shows which account is signed in (Claude Code, Gemini agy, Gemini CLI, Codex CLI, GitHub Copilot, Cursor, and optional fields for Grok / OpenCode Go). Account details stay local and are never logged or sent in reports.
- **Fixed: missing CPU fan speed on some motherboards.** CPU fan readings now also check motherboard fan controllers (SuperIO sub-hardware) so systems whose CPU fan is reported there show speed instead of staying blank.
- **Settings stays open when you press Apply.** Changes that reload the sidebar (such as Acrylic blur, card panels, load bars, or language) now keep the Settings window open in place with an "Applying changes..." indicator and restore your tab, selected monitor, window position and scroll position.
- **Clearer wording throughout Settings.** Polished labels, descriptions and prompts for plain, consistent English, and moved all Settings text into language resources so future translations cover the whole window.
- Internal: the 4,400-line monitoring source file is split into focused files. No behaviour change.

## 4.5.6 (released 2026-11-16)

- **AI usage logins stay alive.** When Claude's access token (about 8 h) expires, SideMon lets the Claude CLI renew it in the background, the same way other usage monitors do: first `claude auth status` (no model call), and only if the token is still expired one minimal `claude -p .` from a neutral folder. At most 3 tries per expired token, 10 minutes apart; SideMon still never reads out, stores or writes the token. On by default; turn off with "Renew Claude login automatically".
- **Login changes show up within about 5 seconds.** SideMon fingerprints each provider's stored login (Claude, Codex and Gemini CLI credential files; agy's Windows Credential Manager entry) and re-polls as soon as it changes, so a CLI token refresh, a new sign-in or an account switch replaces the 'expired' or old-account values right away. The secret is only hashed in memory.
- **Provider logos** next to each AI usage name (Claude, agy, Gemini, Codex, Copilot; icons from Lobe Icons, MIT). Toggle: Settings > Monitors > AI CLI Usage > Show provider icons.
- **Smarter fit to screen.** Auto-fit now keeps your chosen scale as the target: it shrinks when monitors are added and grows back when they are removed. The new "Fit to screen now" button next to the checkbox resizes the sidebar so its monitors fill the screen height (larger or smaller) and keeps that as your scale.
- **New AI usage providers** (off until ticked in Settings > Monitors > AI CLI Usage; request shapes follow rozsazoltan/quota-usage-monitor):
  - **Cursor**: uses the Cursor app's own sign-in (read-only from its local state database), or `CURSOR_SESSION_TOKEN`. Shows Auto + Composer and API usage for the billing cycle.
  - **Grok Build**: sign in with `grok login`; reads `%USERPROFILE%\.grok\auth.json` (`GROK_HOME` overrides). An expired session is renewed by the CLI itself. Shows the credit pool.
  - **OpenCode Go**: set `OPENCODE_GO_WORKSPACE_ID` + `OPENCODE_GO_AUTH_COOKIE`, or create `%APPDATA%\opencode-go\config.json` with `workspaceId` and `authCookie` (the `__Host-console_session` cookie from opencode.ai); opencode's own login is also picked up. Shows 5-hour, weekly and monthly usage. Treat that config file as a password.
  - **GitHub Copilot** additionally finds the Copilot CLI login (Windows Credential Manager) and `COPILOT_GITHUB_TOKEN` / `GH_TOKEN` / `GITHUB_TOKEN`.
  - These were checked against sample responses only; no Cursor, Grok or OpenCode Go account was available for a live test.
- **Fixed: network monitors appearing by themselves after a reload.** Adapters SideMon had never seen (VPN, Hyper-V vEthernet, Wi-Fi Direct, ...) were listed as ticked in Settings, so the next Apply saved them as enabled. New adapters are now unticked everywhere. Adapters already saved as enabled stay that way; untick unwanted ones once in Settings > Monitors > Network.
- **Per-model AI usage bars.** Claude Code reports some models with their own weekly cap (for example **Fable**), and agy reports per-model limits (for example **Gemini 4 Argon**). Both were ignored before; each now gets its own bar, labelled with the model name. agy's per-model line gives a remaining percentage like the other agy lines; this is read the same way.
- **Codex / ChatGPT per-model limits.** OpenAI's usage endpoint lists separately metered models or features under `additional_rate_limits` (documented in the official Codex client). SideMon now shows each as its own bar named after the limit, for example a model on its own cap such as ChatGPT Astra. Checked against the official client's test data only; the exact name a given model reports is not known until a subscriber's account returns it.
- **Turn individual AI usage bars on or off.** In Settings > Monitors > AI CLI Usage, each provider now lists the bars it reported (5-hour, Weekly, Fable Weekly, Gemini 4 Argon Weekly, ...) as checkboxes. Untick a bar to hide it from the sidebar. The list fills in after the provider has been refreshed once.
- **New Settings design.** The Settings window now looks and works like Windows 11 Settings: a left navigation menu with icons, each option as a card with a short explanation, toggle switches instead of checkboxes, and Fluent-styled dropdowns, sliders and buttons. Layout is grouped into Position, Size (with the Fit now button next to the auto-fit switch) and Behavior. The Monitors page lists monitors with their own on/off switches; AI providers each get a card with their logo, status, sign-in/renew buttons and the per-bar toggles as pills, with the custom path under Advanced. A new About page shows the version and a Check for updates button.

## 4.5.5 (released 2026-11-11)

- **Fixed: crash on Apply in Settings.** Opening Settings while the sidebar was still loading or reloading left the hardware list empty, and Apply then failed with `ArgumentNullException: Value cannot be null (Parameter 'source')` in `SettingsModel.Save`. Settings now falls back to the saved hardware list. Found through a report sent with Send log to developer.
- **New: one-click update.** Clicking the update notification (or the tray menu item, or the Settings button) downloads the installer from the GitHub release, checks its size and SHA-256 against the values GitHub reports, runs the setup in progress-only mode and restarts SideMon when it finishes. If the installer cannot be found or verified, the release page opens instead. Only builds that contain this feature can use it, so 4.5.5 itself must still be installed by hand once.

## 4.5.4 (released 2026-11-09)

- **Fixed: sidebar and sensors freezing after waking the PC from sleep.** Session unlock and power-mode transitions were querying window visibility off the UI thread, causing unhandled exceptions that left the sensor update timer halted. Resuming from sleep and session transitions are now safely dispatched to the UI thread.
- **Fixed: AI Usage monitor getting stuck on wake.** Stale in-flight fetching flags from interrupted requests before sleep are now automatically cleared upon waking, resetting next-poll deadlines so AI quota refreshes immediately on resume.
- **Fixed: crash `Could not load System.IO.MemoryMappedFiles` when opening Settings or initializing RTSS overlay.** Preloaded `System.IO.MemoryMappedFiles` into the runtime resilience assembly cache with retries and isolated the memory-mapped file check to prevent JIT-time assembly resolution failures post-wake/boot.
- **Fixed: AI Usage monitors not reflecting an account switch made outside SideMon.** Every time the sidebar is shown, all AI usage providers (Claude, agy/Gemini, Codex, Copilot, Gemini) now force-refresh immediately instead of waiting up to the 5-minute normal poll interval. Switch accounts in agy (or any CLI), open SideMon, and the new usage appears right away.

## 4.5.0 (released 2026-10-14)

- **Send log to developer.** Settings > General > Support opens a preview of exactly what would be sent - SideMon and Windows versions plus the tail of the error log, with your Windows user name, computer name, file paths, e-mail addresses, IP addresses and anything token-like replaced - and sends it only when you press Send. After a crash SideMon offers the same report (default answer: No) and never opens the log file for you. Reports go to a private repository through a relay on pishonstudio.com.
- **AI Usage: expired logins are easier to handle.** When Claude Code's (or another provider's) login expires, the last known values stay on screen, dimmed, with their age instead of a bare error. Claude has a **Renew** button (runs `claude auth status`; a tiny prompt only after you confirm) and an optional automatic renew, off by default. Every provider has a **Sign in again** icon on the sidebar card (shown only while logged out or expired, can be switched off) and in Settings; it opens that CLI's own login in a terminal window and you complete the sign-in yourself. SideMon still never reads or writes the tokens.
- **Shrink automatically to fit works from the real screen size.** It uses the usable height of the monitor you selected (the taskbar is excluded; with an auto-hiding taskbar the full height is used), correct per-monitor DPI, applies at once instead of after the next reload, and re-fits when the content grows (for example when the AI Usage rows load).
- **Language changes no longer need a restart.** After Apply the sidebar and tray reload and Settings reopens in the new language on the same tab. Arabic and Turkish were present but unreachable; they can now be selected. Texts added in this release are not translated yet and appear in English.
- **Five more fonts:** Barlow Condensed, Exo 2, Inter, JetBrains Mono and Oxanium (all open licences, included in the installer; licences in the Fonts folder).
- **Desktop Blur: Blur Amount slider and frosted cards.** The Windows compositor blurs the whole window and cannot blur each card separately, so the slider changes the strength of the glass tint and the frosting of the cards.
- **Lighter.** Concurrent garbage collection is off, idle redraws are gone, polling pauses while the PC is locked or asleep, fewer allocations per refresh, and hardware sensors are only opened for monitors that are on. In a controlled 90-second benchmark the working set fell from about 196 MB to 143 MB; results on your PC will differ.
- **Fixed: SideMon crashed on every first run** - on a fresh install, or on a PC with no saved settings, it died at startup with "Sidebar.ico is not a valid value for Boolean" before the first-run setup window could appear. This bug was introduced in 4.3.1 and is present in 4.3.1, 4.3.2 and 4.4.0; anyone who already has a settings file never saw it. The first-run setup also no longer logs a spurious error when it finishes.
- **Fixed: starting a second copy of SideMon crashed** with an unhandled error while shutting down. It now exits quietly.
- **Fixed: an empty sidebar when the hardware library fails to start.** RAM, drives, network, clock and AI Usage still show, with a hint to run SideMon as administrator.
- Fixed: "last updated just now ago" wording; error-log dates no longer use the Arabic (Hijri) calendar; a crash-report send could appear to hang.
- Known limits: tested on one PC (Windows 11 26300, one monitor, 100% scale). The shrink-to-fit maths for other resolutions, DPI levels and taskbar positions was checked with calculations, not on real hardware. The Blur Amount effect was checked by rendering only. Sign-in buttons for Gemini CLI, Codex and Copilot could not be tested because those CLIs are not installed here.

## 4.4.0 (released 2026-10-10)

- **Real desktop blur.** The old "Desktop Blur (Glass)" was a fake: it screenshotted the desktop once and blurred the picture, so it went stale whenever the wallpaper or windows changed. It is replaced by real Windows acrylic, the same live compositor blur the taskbar and Start menu use, tinted by your Background color and Opacity. Verified on Windows 11 (build 26300). Needs Windows 10 1803 or newer; older systems fall back to the solid tint. The Blur Strength, Blur Width and Edge Fade controls are gone because the real effect has no equivalent.
- **Colored Bars are independent of Card Panels.** Settings > Customize > Panels has a new "Colored Bars" checkbox, so the slim load bars can be shown with or without cards. Until you change it, it follows your current Card Panels setting. Accent Color stays editable when cards are off.
- **Fixed: SideMon disappearing after Win+D / "Show desktop".** After the shell minimized everything it raised the desktop window above SideMon, and the usual "move to top" call reports success without moving past it. SideMon now reacts to minimize events, re-checks for a few seconds, runs a 1.5 s watchdog, and inserts itself directly above the desktop window. Tested with three consecutive Win+D cycles: the desktop never ended up above the sidebar.
- **Settings window overhaul.** Every tab is reorganised into titled sections with short descriptions, aligned labels, and sliders that show their value and unit. "Advanced" is now "Layout" and "Customize" is now "Appearance"; driver options are in a collapsed section; FPS-overlay and accent-colour options are greyed out until relevant; long tabs scroll. No setting was removed (all 73 bindings kept). The Monitors tab is rebuilt as a monitor list plus one scrolling settings pane for the selected monitor (the old expandable rows clipped their settings and trapped the mouse wheel), with Hardware / Metrics / Options & Alerts sections and a clearer AI Usage provider table. Checked by rendering the tabs; click-through behaviour was not exhaustively tested.
- Known limits: the glass was tested on one PC (Windows 11 26300).

## 4.3.2 (released 2026-10-09)

- **Fixed: crash / restarts caused by a `NullReferenceException` in property-change notifications** (`BaseMetric.NotifyPropertyChanged`, reported in a user's error.log in bursts of several per second, followed by SideMon restarting). The 4.3.0 change that moves sensor updates onto the UI thread re-read the `PropertyChanged` event inside the deferred callback; when the sidebar was reloaded or rows were rebuilt in the meantime the event was already unsubscribed and the callback threw. The handler is now captured before it is queued, and every other property-change notification in the app (metrics, monitors, panels, settings, graph, sidebar and changelog models) now reads the event once, so none of them can hit this race. Reproduced with a test that raised 300 updates from a worker thread and unsubscribed before the UI thread ran: 900 unhandled exceptions before, 0 after.
- Fixed: a missing Task Scheduler startup task (a normal state) was written to error.log as an error on every launch; it is no longer logged unless the check really fails.

## 4.3.1 (released 2026-10-09)
- **Fixed: SideMon could cover the tray "^" (hidden icons) popup.** In the desktop-widget lift (Win+D / bare desktop) and in Always On Top mode SideMon placed itself above ALL topmost windows, which includes the taskbar and its overflow flyout, so the popup opened underneath the sidebar. It now inserts itself directly beneath the lowest topmost shell window (taskbar, tray overflow, Start/Search, jump lists, tray menus) or, for the bare-desktop lift, only at the top of the normal window band, so it can never be above a shell flyout. Shell flyouts taking the foreground no longer trigger any z-order change. Checked by opening the real tray overflow popup and reading the actual window stack.
- **Crash Prevention**: Improved defensive coding across startup paths, monitor detection, performance counters, and settings loading to prevent crashes on diverse hardware configurations. Unhandled exceptions are now safely logged.
- **UI Scale Auto-Fit**: Added a toggle for "Shrink automatically to fit the screen" (enabled by default). The UI Scale slider is no longer hard-capped below 1.00 when auto-fit reduces the scale, allowing you to freely adjust it up to 3.00.
- **Settings Window Improvements**: The Settings window now appears in the taskbar, opens correctly above other windows, displays the app's proper icon, and is titled "SideMon Settings". Renamed user-facing product references from "Sidebar Diagnostics" to "SideMon".
- **Update Notifications**: SideMon now checks 1 minute after launch and then every 6 hours (before: once per launch, so a long-running copy never noticed), falls back to the release page when GitHub's API is rate-limited, and shows a one-time notice per version even when the tray icon is hidden. Improved update checks to show a persistent tray menu item and a notice in the Settings window when an update is available. The tray balloon notice now reliably displays even if it was triggered before the desktop loaded.
- **AI Usage Improvements**: Renamed "AI CLI Usage" to "AI Usage" and "agy (Antigravity)" to "Gemini (agy)". Added an option to hide Claude/GPT bars for the Gemini (agy) provider.
- **AI Usage Accuracy**: Stale usage values are now dimmed with a "last known" age to distinguish them from live data. Polled quotas that have already reset now correctly show "resets now - refreshing" instead of a meaningless percentage. Added plan names (e.g. "Pro") to the Claude Code and Codex headings.

## 4.3.0 (released 2026-10-07)

- **Z-Order & Focus Fixes**: Added `WS_EX_NOACTIVATE` and intercepted `WM_MOUSEACTIVATE` to prevent the widget from stealing focus. Added centralized Z-order policy that respects Win+D behavior without covering ordinary application windows.
- **Display & Sleep Auto-Recovery**: Sidebar now correctly repositions and restores Z-order after waking from sleep, display changes, or Explorer crashes.
- **Stability & Crash Prevention**: Added global exception handling (`DispatcherUnhandledException`, `TaskScheduler.UnobservedTaskException`), single-instance mutex, and capped `ErrorLog` file size at 1MB. Settings are now saved atomically with a `.tmp` swap, and a corrupt settings file is now preserved as `.bak` and replaced with defaults instead of crashing.
- **Thread Safety**: Fixed cross-thread property updates that could cause WPF binding exceptions by dispatching `NotifyPropertyChanged` back to the UI thread.
- **UI Tweaks**: Added "Always On Top" toggle and "Reset Position" shortcuts directly to the tray menu.
- **New: AI CLI Usage monitor** (Settings > Monitors). Shows 5-hour / weekly / monthly quota use, with a bar and a reset countdown, in the same row style as every other monitor. Providers: Claude Code, agy (Antigravity: both the Gemini and the Claude/GPT quota groups), OpenAI Codex CLI, GitHub Copilot, and detection for Gemini CLI. Every provider is OFF by default, only ticked providers are ever polled (read-only, at most every 5 minutes, off the UI thread), the last good value is kept and marked stale on failures, and HTTP 429 / Retry-After is honoured. Credentials are only read: SideMon never refreshes, writes, logs or shows a token.
- Claude Code: reads `CLAUDE_CONFIG_DIR` as well as `%USERPROFILE%\.claude`; when the short-lived access token has expired (only the Claude CLI renews it) SideMon skips the request and re-checks every 30 seconds, so the row recovers as soon as the CLI has refreshed it.
- GitHub Copilot: signed-in-but-no-plan accounts show "No Copilot plan" instead of an error; `gh auth token` is only run by the background poll, never while the Settings window opens.
- AI CLI Usage layout: each provider is a heading, every limit is one tidy line (label left, percentage right) with its bar, and the reset countdown sits on a small dimmed line underneath, so nothing wraps in a narrow sidebar.
- Each provider has an optional "Custom path" in Settings for unusual installs (a credentials file/folder, or the agy executable).
- Fixed (found in review): the agy helper process is always reaped, old usage rows are released on the UI thread after WPF has unbound them, the custom path and status columns update change tracking (Apply/Cancel), numeric Copilot reset dates are parsed, and a server Retry-After longer than an hour is respected.

## 4.2.2 (released 2026-10-01)

- Fixed: pressing "Show Desktop" (`Win+D`) or "Minimize All" (`Win+M`) caused SideMon to minimize and disappear as if it were a normal application window. The Windows Shell minimizes windows during Win+D by dispatching `WM_WINDOWPOSCHANGING` with `SWP_HIDEWINDOW` (`0x0080`) and attempting to move windows to off-screen coordinates (`-32000, -32000`). SideMon now intercepts these messages in its window procedure hook, stripping `SWP_HIDEWINDOW` and blocking off-screen coordinates so it stays permanently pinned on screen like a true desktop widget.
- Fixed: shell `WM_SYSCOMMAND` `SC_MINIMIZE` and external `WM_SHOWWINDOW` hide requests are now blocked while the sidebar is open, preventing external minimize signals from affecting the window while keeping intentional tray-menu Show/Hide functioning properly.
- Fixed: in Desktop Widget mode (`Always On Top = false`), pressing Win+D could leave SideMon hidden beneath the Windows desktop layers (`WorkerW` / `Progman`). The desktop event hook now detects when the desktop is foreground, accurately filters out 0x0 and off-screen dummy windows that previously broke desktop detection, and immediately lifts SideMon above the wallpaper layer. When you refocus an ordinary application window, SideMon drops back beneath active windows as expected.
- Fixed: the `ShowDesktop` hook was previously bypassed if "Always On Top" was enabled without Glass background; it is now active unconditionally so Z-order is consistently maintained.

## 4.2.1 (released 2026-09-08)

- Fixed: the sidebar could still be Alt+Tab'd to. In 4.2.0 the "hide from the task switcher" behavior was tied to the "Desktop Widget Mode" checkbox, which was off in some existing configs, so the tool-window style was never applied. The sidebar is now always a tool window - out of Alt+Tab / the task switcher, off the taskbar, and shown on every virtual desktop - and the now-redundant "Desktop Widget Mode" checkbox has been removed from Settings > Advanced. The FPS overlay was already unconditional as of 4.2.0.

## 4.2.0 (released 2026-09-08)

- Fixed: SideMon still showed up in Alt+Tab / the task switcher even though "Toolbar Mode" was on by default. The tool-window style that hides it was being applied only after the window had already been shown once, and Windows only re-checks Alt+Tab eligibility when a window goes from hidden to shown, so the change never took effect on a normal launch. It's now applied before the window is first shown, so SideMon stays out of the switcher, and toggling the setting at runtime now bounces the window's visibility so the change takes effect immediately without a restart.
- "Toolbar Mode" is renamed "Desktop Widget Mode" (same setting, still on by default) with a clearer description: SideMon behaves like a desktop gadget - off the taskbar, out of Alt+Tab, shown on every virtual desktop - unless you turn it off to treat it as a normal switchable window.
- Turning off "Always On Top" now makes the sidebar a true desktop-level widget: it sits pinned at the bottom of the window stack so ordinary windows always cover it, and it lifts back into view only while the desktop itself is brought forward (Win+D / "Show desktop"). Previously an un-pinned sidebar floated loose in the middle of the z-order. "Always On Top" on (the default) is unchanged.
- Fixed: the FPS overlay could be Alt+Tab'd to and appeared in the task switcher. It's now a proper tool window (set before it's first shown), so it stays out of the switcher like the sidebar. Its click-through style is applied at the same point.
- Fixed: enabling/disabling individual metrics (Monitors tab) took effect on the live settings immediately and could not be undone with Cancel - the Settings dialog was editing the same metric objects as the running app instead of a private copy. It now edits a real copy, so Cancel discards metric changes and only Save/Apply commits them. This also closes a path where an unrelated automatic settings save (such as the auto-fit UI-scale writer) could quietly persist metric changes you had cancelled.
- New Motherboard monitor: chipset/VRM temperature, case fan, and voltage sensors, available from the Monitors tab like any other monitor type.
- New Battery monitor: charge level, time remaining, charge/discharge rate (Watts), and voltage. On a desktop with no battery this monitor simply shows nothing, the same as any other unavailable hardware.
- New FPS overlay (Settings > Overlay tab): a small, minimalist, click-through counter that can sit in any of the 4 screen corners with adjustable opacity, matching the sidebar's accent color/theme. It reads live frame stats from RivaTuner Statistics Server (RTSS) if installed and running, rather than SideMon hooking into games itself - real per-game FPS capture requires intercepting each graphics API's present call, which is exactly what RTSS already does. Without RTSS running, the overlay shows "No RTSS" instead of a number.
- Per-core CPU load and per-core CPU clock breakdowns were already available in the CPU monitor's row details (Monitors tab) - per-core load is enabled by default.
- Disk read/write throughput (Drives monitor) was already available and enabled by default.
- Fixed: the installer could freeze on "Setup is preparing to install SideMon on your computer" while an older version was still running. This came from Inno Setup's automatic Restart Manager check (`CloseApplications=yes`), which can stall waiting on a running app's window to respond; the installer already force-closes the app itself via `taskkill /f` right before copying files, so the redundant automatic check is now disabled.
- New Vertical Align setting (Top/Middle/Bottom, under Customize > Layout & Text) controlling where content sits when it's shorter than the screen.
- Content that overflows the screen height (many drives, a larger font, a higher UI scale) now shrinks automatically to fit, instead of scrolling or clipping. Scrolling was removed entirely: with Click-Through enabled the sidebar was never actually scrollable in the first place, since click-through makes the whole window mouse-transparent by design. Auto-fit works by measuring the enabled monitors/drives and, if they're taller than the screen, writing the scale needed to fit into the UI Scale setting (Advanced tab) - the same setting you can also set manually. This means UI Scale now reflects the real effective scale at all times, and shrinks the whole sidebar (not just the drive list) when things don't fit; it renders at full size (UI Scale 1.0) whenever everything already fits. The computed value is rounded to 2 decimal places.
- Fixed: the auto-fit check ran before the drive/monitor list had actually finished rendering, so it measured a near-empty layout and never detected real overflow (e.g. enabling more drives in the Monitors tab). It now waits for layout to genuinely go quiet (debounced) before measuring, which is reliable across repeated Monitors tab changes, not just on first launch.
- Hard cap: once your enabled monitors need more room than the screen at full size, UI Scale can no longer be raised past the point where it would overflow again. The Advanced tab shows a note explaining the cap and how to lift it (disable some monitors/drives).
- Fixed: the cap/scale could get stuck too low even after removing enough monitors to fit again. The available-height check was reading the window's own Height property, which gets silently corrupted the first time UI Scale changes (a pre-existing side effect of legacy DPI-scaling code reacting to any UI Scale change, not something introduced by auto-fit). It now reads the monitor's real work area directly, which UI Scale changes can't affect.
- Toggling "Run at Startup" now shows a confirmation dialog on save: success ("SideMon will now start automatically when you log in") or a warning if the scheduled task couldn't be created/removed, instead of failing silently with no feedback at all. This is exactly the kind of failure that hid the 4.0/4.1.0 startup bug for so long.
- Fixed: in Desktop Blur mode, using tray menu Show after Hide brought the sidebar to the front of other windows instead of staying behind them. `Show()` re-activates and raises a window to the top of its z-band regardless of prior state; the bottom-of-stack/non-topmost policy is now reapplied every time the sidebar is shown, not just once at launch.

## 4.1.2 (released)

- New: General settings now shows PawnIO driver status directly, with a manual "Install PawnIO Driver" button and progress indicator when it's missing, so you're not solely dependent on the automatic startup prompt.
- Fixed: the PawnIO driver install prompt could fail to ever appear on startup. It was scheduled at the lowest dispatcher priority (ApplicationIdle), but continuous sensor-polling UI updates could keep the dispatcher queue from ever going fully idle, starving it out indefinitely. It's now scheduled with a short fixed delay instead, so it reliably runs.
- Failures in the PawnIO prompt flow are now caught and written to `error.log` instead of silently disappearing.

## 4.1.1 (released)

- Fixed: opening Settings could crash if a removable/USB drive was monitored and became briefly unavailable (a stale performance-counter instance is now skipped instead of crashing the reload).
- Fixed: the guided PawnIO driver install could fail with "the process cannot access the file" on a retry, because it reused the same temp file path as a prior attempt.

## 4.1.0 (released)

### Card panels
- New card panel style: each monitor group renders as a rounded dashboard card with a subtle border, similar to gaming performance overlays. On by default; switch back to the classic flat look under Customize > Panels.
- Accent color setting (default cyan) used for card icons and load bars, with a color picker.
- Slim accent load bars under every percentage metric in card mode.
- Fixed: GPU VRAM bar showed permanently full when "Show VRAM in GB" was enabled; bars now follow each metric's normalized percentage.

### Background system overhaul
- Background is now one of three exclusive styles: Solid Color, Windows Accent Color, or Desktop Blur (Glass). Picking one disables the controls that do not apply.
- Desktop Blur renders your actual wallpaper file (honoring Fill, Fit, Stretch, Center, Tile, and Span layouts) instead of photographing the screen, so open windows can never leak into the glass and there is no capture flicker.
- Pixel-perfect alignment between the glass and the real wallpaper behind it, including on scaled displays.
- New Blur Width slider: the glass pane can extend beyond the sidebar itself and dissolve into the desktop via Edge Fade. Screen space reserved for maximized windows stays at the sidebar width.
- Blur strength and edge fade now apply only in Desktop Blur mode; Solid and Accent backgrounds are never masked or faded.
- Fixed: background could disappear when applying settings while the settings dialog overlapped the sidebar; appearance changes now rebuild the sidebar cleanly.

### Desktop integration
- In Desktop Blur mode the sidebar sits at the bottom of the window stack: other windows always cover it, preserving the illusion that it is part of the desktop. Always on Top is disabled in this mode.
- Win+D and the taskbar's show-desktop button no longer hide the sidebar on Windows 11 24H2+; it stays visible as part of the desktop and drops back behind windows when you resume work.
- Clicking the desktop while windows are open no longer raises the sidebar above them; it only comes forward when the desktop is actually shown (all app windows minimized).
- When lifted on the bare desktop, the sidebar stays in the normal window band: the taskbar, tray, and tray flyouts always render above it, and show-desktop no longer flickers.

### Settings window
- Widened to a two-column layout with grouped sections: Layout & Text, Background, Panels, Alerts, Clock & Header.
- Window height is capped to the working area so Save/Apply always stay above the taskbar on any resolution; content scrolls if needed.
- Clearer labels and tooltips throughout; labels no longer clip.

### First-run reliability
- The PawnIO driver prompt no longer blocks app startup; it now runs after the sidebar is already visible, with a small progress window while the driver downloads and installs, instead of appearing to freeze with no feedback.
- Sensors reload automatically after the driver installs successfully, so CPU/GPU values populate without restarting the app.
- A hardware/driver failure on a fresh machine no longer crashes the whole app with a raw error dump; it degrades to showing no panels (logged) instead, and the app keeps running.
- Unhandled errors now show a short, readable message with an option to open the error log, instead of a full stack trace dialog.
- The self-contained installer bundles the .NET runtime; installing from `SideMon-<version>-Setup.exe` should never prompt for a separate .NET download. If you saw one, it likely came from a stray/older non-self-contained build.
- The uninstaller now offers to also remove the PawnIO sensor driver (opt-in, off by default, since other hardware-monitoring apps may depend on it). There is nothing to remove for .NET: SideMon never installs a system-wide runtime.
- After the PawnIO driver installs successfully, SideMon now asks with a small dialog ("Reload Now" / "Later") instead of silently reloading, so you know it happened and stay in control of when the reload occurs.
- Fixed: the PawnIO driver install failed with "Unknown argument: /S". PawnIOSetup.exe is not an NSIS installer and uses its own CLI (`-install -silent`); the wrong flag meant automatic driver installation never actually worked.
- Fixed: launching SideMon right after installation could fail with "CreateProcess failed; code 740, the requested operation requires elevation." The installer's post-install launch step now uses ShellExecute, which correctly negotiates UAC for the app's own elevation requirement.
- Fixed: "Run at Startup" never actually created a working scheduled task. `schtasks /create` was called with `/rl HIGHEST` combined with `/xml`, a combination schtasks rejects outright (exit code 5); the failure was silent because nothing checked the result. This has likely never worked. The command no longer passes the conflicting flag, and schtasks failures are now logged with their real error output instead of disappearing.

## 4.0.0 (released)

See the v4.0.0 GitHub release: .NET 8 migration, SideMon rename, Libre Hardware Monitor 0.9.6 with guided PawnIO install, frosted-glass background, bundled fonts, minimalist icons, fullscreen auto-pause, background sensor polling, update notifications, self-contained installer.
