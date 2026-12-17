# Changelog

All notable changes to **Lumière Media Player** are documented in this file.
Releases are published as signed multi-architecture Windows packages (`x64` & `ARM64`) via [GitHub Releases](https://github.com/trailblazer-99/Lumiere/releases) and distributed through [trailblazer-99.github.io/Lumiere](https://trailblazer-99.github.io/Lumiere/).

## [Unreleased]

### Fixed
- **Lumex Collection & Clean Shutdown Stability:** Prevented unloaded `ItemsRepeater` collection-reset crashes (`0x80004005` / `0xC000027B`) by enabling page caching, detaching repeaters on unload, and reconciling Lumex collections in place; ensured clean WebRTC transport/runtime teardown during shutdown.
- **Dependencies:** Upgraded `Microsoft.WindowsAppSDK` to `2.7.2`, `Windows.SDK.BuildTools` to `10.0.28000.3231`, `Concentus` to `2.2.3`, Azure Functions Worker SDK/HTTP extensions, MSTest `4.5.3`, and `web/` Next.js patch packages.

## [1.0.1.168] - 2026-12-16

### Added
- **Smart TMDB TV & Episode-Name Matching:** Automatically resolves TV show posters, backdrops, logos, and exact episode metadata even for unnumbered files containing `Show - Episode Name` or show/season folders.
- **Dual Fluent Design 2 Web Portals:** Upgraded GitHub Pages installer portal (`website/`) and interactive Next.js + Fluent UI React 9 portal (`web/`).
- **Lumex P2P Quality & Source Badges:** Added Lumex source badges on `MediaCard` and hover preview cards with unified cross-quality identity matching.

### Improved & Fixed
- **Lumex Cross-Device LAN Streaming:** Stabilized Media Foundation DXGI handling, CMAF `moof` timestamp rebase, variable timeline seeking, TrueHD audio fallback, peer poster sync, and pooled Fluent cards.
- **Startup & Settings Polish:** Applied Tier 1 cold-start optimizations, fixed horizontal `ComboBox` layout shifts across Settings controls, resolved the `FocusVisualPrimaryThickness` startup exception, and fixed Settings update button readiness (`CanInstallUpdate`).

## [1.0.1.156] - 2026-11-13

### Added
- **Universal Web & Terminal Installers:** Streamlined signed `.msixbundle` (`x64` & `ARM64`) distribution with `install.ps1` certificate trust automation, developer-mode configuration, and Windows App Installer support.
- **Expanded Streaming Hub:** Added integrated Netflix and Prime Video portals alongside YouTube, Twitch, Watchmode/TMDB catalogs, and persistent local watchlists.
- **Lumex Local Media Sharing:** Peer-to-peer local library discovery and cross-device playback foundation.

### Core Capabilities
- **Hardware-Accelerated HDR Video:** Direct3D 11/12 playback with HDR10, HLG, and Dolby Vision support, selectable tone mapping, and DDC/CI peak monitor brightness overrides.
- **10-Band Audio DSP:** Preamp, 10-band graphic equalizer (`31Hz`–`16kHz`), curated presets, crossfade (`0`–`10s`), gapless playback, stereo balance, and mono mixdown.
- **Multi-Provider AI & Privacy-First Cloud Proxy:** Semantic search, smart EQ categorization, and synced lyrics translation powered by Google Gemini / local Ollama / offline heuristics behind `LumiereProxy` with zero client secret exposure and zero telemetry.
