# Lumiere UI Automation Smoke Test Report
**Timestamp:** 2026-11-14 16:23:41  
**Overall Status:** FAILED  

### Summary
| Metric | Value |
|---|---|
| **Total Scenarios** | 10 |
| **Passed** | 9 |
| **Warnings** | 0 |
| **Failed** |  |

### Step Results
| Scenario | Status | Details | Time |
|---|---|---|---|
| Process Launch | PASS | Started LumiereMediaPlayer.exe (PID: 26252) | 16:23:35 |
| Window Hook | PASS | Found main UI Automation window 'Lumière Media Player' in 3085ms | 16:23:37 |
| Window Pattern Supported | PASS | VisualState: Maximized, CanMaximize: True, CanMinimize: True, IsModal: False | 16:23:37 |
| Window Bounding Box | PASS | Valid dimensions: 1938 x 1038 at (-9, -9) | 16:23:37 |
| Visual Tree Population | PASS | Discovered 44 interactive UI Automation elements in tree | 16:23:37 |
| Fullscreen Transition Request | FAIL | Window bounds did not expand for fullscreen (1938x1038 -> 1938x1038) | 16:23:39 |
| Exit Fullscreen Transition | PASS | Dispatched F11 restore. Window restored to 1938 x 1038 | 16:23:41 |
| Crash Log Audit | PASS | Zero unhandled crashes detected during session | 16:23:41 |
| Visual Diagnostics Telemetry | PASS | No swapchain occlusion anomalies recorded in playback log | 16:23:41 |
| Graceful Shutdown | PASS | Process exited cleanly (ExitCode: 0) | 16:23:41 |
