# 🛡️ Lumière Media Player — Architectural Guidelines & Workspace Rules

This repository implements **Lumière Media Player**, a native WinUI 3 / .NET 10 desktop media player for Windows 10/11.

---

## Key Subsystems & Architectural Rules

### 1. Direct Docking Video Presentation
- On `VideoPage` in windowed mode, `GlobalVideoPlayer` must be docked directly inside `VideoPlayerHost.Children.Insert(0, GlobalVideoPlayer)`.
- Never attempt to float `FloatingVideoContainer` over `VideoPage` via margin tracking; native XAML visual tree layout handles positioning and resizing without coordinate lag or navigation rail occlusion.
- In fullscreen mode, `GlobalVideoPlayer` transfers to `FloatingVideoContainer` for composition morphing, then docks back into `VideoPlayerHost` upon exit.

### 2. Symmetrical Lifecycles & Memory Management
- Every event subscription (`+=`) must have an exact unsubscription (`-=`):
  - ViewModels implementing service hooks must implement `IDisposable`.
  - Pages must unhook in `OnNavigatedFrom` or `Unloaded`.
- Wrap `ManagementObjectSearcher` in a `using` statement to cleanly dispose WMI/COM handles.

### 3. Concurrency & Async Contracts
- Mutate `ObservableCollection<T>` and UI controls strictly on the UI thread via `DispatcherQueue.TryEnqueue`.
- Zero rogue `async void` methods: only bounded UI event handlers with top-level `try-catch` may be `async void`.
- Thread-safe collections: use `ConcurrentDictionary` and `lock (_lock)` snapshots.

### 4. Build, Testing & Release Standards
- Debug x64 & Release x64 compilation: 0 warnings, 0 errors (`dotnet build LumiereMediaPlayer.csproj -c Debug|Release -p:Platform=x64 --no-restore`).
- Unit tests: Full suite passes cleanly with zero skips/failures (`dotnet test Tests/LumiereMediaPlayer.Tests/LumiereMediaPlayer.Tests.csproj -c Release -p:Platform=x64`).
- Sentinel health suite: All static checks pass (`powershell -ExecutionPolicy Bypass -File tools/MonitoringKit/AppHealthCheck.ps1 -Quick`).
- Shader Recompilation: Recompile `.hlsl` shaders via Windows SDK `fxc.exe` whenever `.hlsl` sources are modified before building.
- Strict Git Guardrail: ABSOLUTELY ZERO git commits under any circumstances (User manages all git commits).
- Scope Guardrail: Completely exclude YouTube (`StreamingYouTube*`) and Twitch (`StreamingTwitch*`) integration files from refactoring, and keep `MediaCard` grid items and tooltips free of Win2D Glassy lenses.
- Lumex P2P & Repeater Safety: Keep `LumexPage`/`LumexSettingsPage` cached (`NavigationCacheMode.Enabled`), detach `ItemsRepeater.ItemsSource` on unload, reconcile collections in place, and shut down WebRTC cleanly via `LumexMeshCoordinator.ShutdownAsync` + `LibDataChannelPeerTransport.ShutdownNativeRuntime()`.
- Project Sync Currency: Check `[Project Sync]` injected commit/working-tree deltas whenever resuming chats or when `HEAD` changes, and re-read modified files + `CHANGELOG.md` before relying on prior turn assumptions.

### 5. WinUI 3 Navigation Pane & Layout Rules
- SplitView Pane Divider: Never place a dividing border directly on `_paneRoot` (its layout width is fixed at 256px). Place the moving border on `ContentGrid` (`BorderThickness = new Thickness(1, 0, 0, 0)`).
- SplitView Ghost Clipping: On pane collapse, apply a `RectangleGeometry` clip to `_paneRoot` to prevent invisible layout overhang from intercepting pointer input on page controls.
- Glassy Nav Pills & Selection Sync: Host `NavItemGlassPill` inside `LayoutRoot` only (purge `NVIRootGrid` orphans, zero margin, unified `8.0` DIP corners, `7.0` DIP inner lens) and call `EnsureSelectedNavItemMatchesCurrentPage()` after pane `MenuItems` mutations so `StreamingNavItem` stays highlighted across streaming subpages.
- MVVM Dispatcher Contract: Inject `IUiDispatcherQueue` into ViewModels to ensure CLI headless unit tests run with `Task.Run` fallbacks without requiring an active Win32 message pump.
- Shell Decoupling: Use domain events (e.g., `PlaybackInitiated`) rather than referencing Window or UI controls from ViewModels.
- Service Interface Contracts: All core and streaming services must expose interfaces (`IWatchmodeService`, `IMusicStreamingService`, `ITmdbService`), be registered as singletons in DI, and bridge through `AppServices`.

### 6. Theme Light & Dark Mode Parity
- Always design, tune, and verify every theme, backdrop (`Mica`, `MicaAlt`, `Acrylic`, `Solid`, `Fluent`, `Cinematic Adaptive`, `Backdrop Studio`, `Glassy` [`AppThemeBackdrop.LiquidGlass`]), control surface, flyout, and chrome change for **both `ElementTheme.Light` and `ElementTheme.Dark`**.
- Resolve `ThemeDictionaries` and code-behind theme brushes against the app's effective theme (`ThemeHelper.GetEffectiveElementTheme()`), never leaking Windows OS Light/Dark brushes when OS theme and App theme differ.
- Keep all subtrees and interactive states in sync on theme switches (`RootGrid`, cached/active pages, nav rail icons, `TransportBar`, `HoverPreviewPopup`, `SplitButton`, ribbons, ComboBoxes, `ContentDialog`, `TvEpisodeQueueOverlay`, and overlays). For `Glassy`, use crystal-clear hover/rail lenses (hover preview bottom-only curves strictly in `Glassy`), live scroll sync, `PageGlassUnderlayHost` anti-self-capture, and Option 1 Smoked Obsidian Crystal over bright/busy regions instead of milky white hazes (`.agents/skills/lumiere-glassy-design/SKILL.md`).
