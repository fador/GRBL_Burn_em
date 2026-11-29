# GRBL Burn'Em — Verification & Fix TODO

Audited issues across the codebase, organized by subsystem and severity.

---

## 1. Laser Safety & Hardware Streaming
- [x] **[Critical]** Remove `\n` from real-time `?` polling and `\u0018` soft reset in `Data\SerialInterface.cs` (`Connect`, `ConnectTcp`, `PollCallback`) to prevent spurious `ok` responses and RX buffer overflow in `JobRunner`.
- [x] **[Critical]** Send `$$\n` after `$X\n` in `Data\SerialInterface.cs` (`Connect`, `ConnectTcp`), remove premature `Write("$$")` from `MainForm.UI.ControlPanel.cs`, and reset `LaserModeEnabled = false` in `Disconnect()`.
- [x] **[Critical]** Fix `CompletionWaitTimeout` and `StatusStarvationTimeout` units in `Data\JobRunner.cs` from 100 ns ticks to milliseconds matching `Environment.TickCount64`.
- [x] **[Critical]** Change default `ToolOnCommand` from `"M3"` to `"M4"` (dynamic laser power) in `Data\MachineProfile.cs` and `Data\AppConfiguration.cs`, and update `GrblGeneratorTests.TestStartupAndShutdown`.
- [x] **[High]** Ensure `JobRunner.FailJob()`, timeout exits, and `SerialInterface.Disconnect()` stop buffered motion and turn off the laser (`M5` / `\u0018`), cancel `_cts`, and clear `_gcodeLines`.
- [x] **[High]** Fix `JobRunner.Pause()` lock synchronization, eliminate 100% CPU busy-spin during pause in `SenderLoop()`, guard single lines > `MaxBufferSize`, fix `Stop()` -> `Start()` thread race, and use exact `"ok"` / `"error:"` matching in `OnSerialLineReceived()`.
- [x] **[High]** Fix `SerialInterface.GetAvailablePorts()` (use `SerialPortStream.GetPortNames()`), increase `WriteTimeout` from `10` to `1000` ms, call `StopPolling()` and clear synchronized `_rxBuffer` in `Disconnect()`, and use `FormattableString.Invariant` in `MoveRelative()`.
- [x] **[Critical]** Replace hardcoded `new GrblGenerator()` in `MainForm.UI.ControlPanel.cs` (`btnStart`) with the active profile's generator (`GetActiveGenerator()`), add `IsConnected` guards to Frame/Outline/Mark/Home buttons, remove duplicate `flow` control add, marshal cross-thread UI calls safely with `BeginInvoke`, and add `"Marlin"` to `GetRegisteredGeneratorNames()`.

## 2. G-Code Generation & Parser
- [x] **[High]** Replace hardcoded `"G1 S0"` in `Data\Generators\GrblGenerator.cs` with `$"G1 {pwmCmd}0"`, and ensure `LaserPath` and `LaserBezier` turn the laser off before `G0` travel moves.
- [x] **[High]** Clamp power percentage to `[0, 100]` in `GrblGenerator` and `MarlinGenerator`.
- [x] **[High]** Fix double rotation of `LaserText` in `GrblGenerator.AddObjectToPath` and `MarlinGenerator.AddObjectToPath`.
- [x] **[High]** Fix `MarlinGenerator` Cut mode closing open `LaserPath`/`LaserBezier` figures, and arm laser at `0` power (`{toolOn} {pwmCmd}0`) before `Rasterizer.Rasterize(...)`.
- [x] **[Medium]** Skip disabled children (`!child.IsEnabled`) inside `LaserGroup` in Cut mode (`GrblGenerator`, `MarlinGenerator`), and guard `RasterLineInterval <= 0`.
- [x] **[Medium]** Close the 4th rectangle side in `GrblGenerator.GenerateFraming`, emit `G0 F{travelSpeed:F0}` in Framing/Outlines/CenterMarks, and ensure `Rasterizer.cs` turns off the laser (`G1 {pwmCmd}0`) and restores travel feedrate after rasterization.
- [x] **[Medium]** Fix `Data\GCode\GCodeParser.cs`: strip `;` and `(...)` comments, distinguish `G` vs `M` codes (`G4` != `M4`, `G5` != `M5`), support `M106`/`M107`, and parse compact tokens like `M3S500`.
- [ ] **[Deferred]** `WorkOrigin` profile setting (`MachineProfile.WorkOrigin`) is currently unused by generators/rasterizer/bounds checks (requires design decision on coordinate transform conventions).

## 3. Data Model, Undo/Redo, Serialization & I/O
- [x] **[High]** Fix `LaserGroup.GetBounds()` to account for `Rotation`, and fix `LaserGroup.CreateRotatedChildren()` nested shape rotation (rotate around shape center, not top-left `Position`).
- [x] **[High]** Fix `HitTest` rotation handling for `LaserCircle`, `LaserRectangle`, `LaserImage`, `LaserText`, and `LaserGroup` (plus `LaserCircle` tolerance inflation and `LaserText` bounds alignment).
- [x] **[High]** Fix `Clone()` omissions (`LaserImage.MaskId`, `LaserText` warp/mode properties, `LaserBezier.Mode`, `LaserGroup.Mode`), `LaserText.UpdateWarpedBounds()` vs `GetPath()` transform order, and GDI+ `FontFamily`/`clipPath` leaks.
- [x] **[High]** Fix undo/redo commands & state: remove deleted objects from `SelectedObjects` in `ProjectState.RemoveObject`; bake rotation when ungrouping rotated `LaserGroup` in `UngroupCommand`; call `path.UpdateBounds()` in `ResizeCommand`; reuse `_newObjects` on Redo in `CloneArrayCommand`; snapshot/restore `LaserBezier.Points` in `NestingApplyCommand`.
- [x] **[High]** Fix `Data\ProjectSerializer.cs`: serialize `LaserText.WarpMethod` & `Anchor`, set `child.Parent` on loaded `LaserGroup` children, deduplicate grouped `LaserImage`s, guard `ImageLibraryIndex >= 0`, dispose temporary `Bitmap`, and clear `SelectedObjects` and `CommandManager` on load.
- [x] **[High]** Fix `Data\SvgExporter.cs` (`CultureInfo.InvariantCulture` float formatting, rotated `LaserGroup` transforms, deduplicated `<clipPath>` IDs) and `Data\Pdf\PdfImporter.cs` (double-scaled `LaserText.Size.Width`).
- [x] **[Medium]** Fix `Data\SvgImporter.cs` (`TryParse` in `ParseDimension`/`startOffset`, empty `PointCount` guard & transform `FontSize` scaling in `ParseTextPath`, dispose `Bitmap`/`Matrix`/`FontFamily`).
- [x] **[Medium]** Fix `ArrayLayoutGenerator.cs` (`LaserBezier` scale/shift and `LaserGroup` center), `CalibrationGridGenerator.cs` (engrave outline `Power = null`), `NestingManager.cs` (`Theta <= 0` infinite loop, rotated groups, `Matrix` disposal), and `PluginManager.cs` (duplicate init guard, `ReflectionTypeLoadException`, undoable `AddObjectCommand`).

## 4. UI, Workbench, Camera & Emulator
- [x] **[High]** Add `tsRow3` (Text toolbar) to `_topToolbarPanel` in `MainForm.UI.Toolbar.cs`.
- [x] **[High]** Fix `MainForm.Actions.cs`: skip global `ProcessCmdKey` shortcuts when focus is in text/numeric inputs, add `Ctrl+X`, clamp `NumericUpDown.Value` assignments, reset text/warp controls on deselection, and dispose `lbmp` on image import.
- [x] **[High]** Save `LastZoom`, stop `CameraManager.Instance`, and dispose `_logTimer`/`_toolTip` in `MainForm.OnFormClosing`; subscribe to `ToolManager.ToolChanged` in `MainForm.UI.Tools.cs`.
- [x] **[High]** Fix `WorkbenchControl.Rendering.cs` & `WorkbenchControl.Interaction.cs`: dispose `Pen` in `DrawGrid`/`DrawOrigin`, honor `OverlayImagePosition`/`OverlayImageSize` in `DrawCameraOverlay`, synchronize `CapturedFrames` access, preserve Snap-to-Grid delta on `OnMouseUp`, update `_lastUpdateTicks`, reset `_isRotating`/`_isMeasuring`, and use `AddObjectCommand` for Text/Bezier creation.
- [x] **[High]** Fix `Data\CameraManager.cs` & `Controls\CameraControl.cs`: fix emulator `IsRunning` and non-blocking `StartCameraAsync`, clone emulator `Bitmap` before closing `MemoryStream`, scale intrinsics in `CaptureCurrentFrame`, marshal `ConnectionStatusChanged` to UI thread and unsubscribe on dispose, reload calibration after file load, guard `LoadSettings` events, and fix EmguCV native memory leaks + 1-channel safety in `Data\CameraCalibrationEngine.cs`.
- [x] **[Medium]** Fix Emulator (`Emulator\EmulatorLogic.cs`, `TcpServer.cs`, `CameraServer.cs`): invariant culture in status string, exact `M3`/`M4`/`M5` matching (not `M30`), keep laser off on `G1` after `M5`, send `ok\r\n` on `$J=` and dispose `_jogCts`, ignore `OperationCanceledException` on SoftReset, preserve trailing bytes after mid-packet `?` and handle real-time `\u0018` in `TcpServer`, and close `CameraServer` client in `finally` with `Flush()`.

## 5. Build, Tests & Regression Coverage
- [x] Add comprehensive regression tests in `Tests\grbl_burn_em.Tests\AuditFixesTests.cs` covering all fixed subsystems.
- [x] Verify clean `dotnet build grbl_burn_em.sln --no-restore` and 100% passing `dotnet test grbl_burn_em.sln --no-build`.
