# GRBL Burn'Em: Laser Control Software

![GRBL Burn'Em logo](logo.png)

A Windows Forms application for controlling laser cutters, built with .NET 9.0. Provides vector/raster design, layer management, 2D sheet nesting, camera workspace alignment, G-code generation, and direct machine control.

*Built out of personal need for laser cutter software where LaserGRBL is too limited and LightBurn is too expensive.*

*Verified on a Comgrow Z1 Pro 20W diode laser with GRBL 1.1 firmware.*

## Screenshots

<img src="./Images/screenshot_1.png" width="200" /><img src="./Images/screenshot_2.png" width="200" /><img src="./Images/screenshot_3.png" width="200" /><img src="./Images/screenshot_4.png" width="200" />

## Plugins

See [PLUGINS.md](PLUGINS.md) for plugin documentation.

## Key Features

### Design & Editing
- **Primitives & Curves**: Draw Lines, Rectangles, Circles, Beziers, interactive Text, Text-on-Path (align/stretch), and formula-driven Mathematical Shapes.
- **Layout & Modifiers**: Move, resize, rotate, flip, Group/Ungroup, Grid Array, Image Masking, Snap-to-Grid, Ruler tool, and drag-and-drop object ordering.
- **Workflow Quality of Life**: Full Undo/Redo history, copy/paste/duplicate shortcuts, persistent view pan/zoom, and an OpenGL-accelerated workbench.

### Import, Export & Projects
- **SVG & PDF Import**: Custom SVG and PDF importers supporting curve flatness control, CSS/hidden-element filtering, `<use>` references, PDF optional content groups (OCGs), Form XObjects, and clipping.
- **Image Rasterization**: PNG, JPG, and BMP import with configurable line interval, bicubic resampling, 1-bit dithering, minimum segment filtering, and automatic transparency/empty-area skipping.
- **Export & Persistence**: Export designs via `File -> Export SVG...`, organize passes with color-coded Layers, and save/load JSON projects with automatic image deduplication.

### Sheet Nesting & Packing
- **2D Irregular Nesting** (`Tools -> Nesting / Packing...`): Packs parts tightly using No-Fit Polygons (NFP), convex decomposition, and a genetic optimizer.
- **Practical Controls**: Configurable sheet dimensions, margins, kerf/part spacing, hole nesting, live layout preview, progress reporting, and early-stop best-result preservation.

### Machine Control & G-Code
- **Multi-Profile Output**: Supports GRBL, Marlin, Plotter, and Dummy profiles with direct serial streaming via `RJCP.SerialPortStream`.
- **Job Setup & Inspection**: Low-power bounding-box framing, object outlines, center marks, live serial console, and a G-code previewer with per-item toggles.

### Calibration, Camera & Emulator
- **Power/Speed Calibration**: Generate customizable Cut (Vector) or Engrave (Raster) test grids to dial in material settings.
- **Camera & Workspace Scan**: Head-mounted camera lens calibration (Zhang's method), laser-to-camera offset calibration, and fast serpentine bed scanning overlaid directly on the workbench.
- **Built-in Emulator**: Virtual GRBL controller and camera emulator (`Emulator/`) for testing workflows and G-code without hardware connected.

## Getting Started

### Prerequisites
- **.NET 9.0 SDK**
- **Windows OS** (required for Windows Forms)

### Build, Run & Test
```bash
dotnet build
dotnet run
dotnet test
```

## Quick Usage

- **Navigate Workbench**: Right-drag to pan, scroll wheel to zoom.
- **Draw & Edit**: Pick drawing/measuring tools on the left panel; adjust X/Y/Width/Height/Rotation (and Text / Text-on-Path options) in the top properties bar; manage Machine, Layers, Objects, and Console on the right.
- **Import & Settings**: Use `File -> Import File...` or `File -> Export SVG...`, and configure import/machine defaults in `File -> Options...` (e.g., the `Files` tab).
- **Advanced Tools**: Access `Tools -> Nesting / Packing...`, `Tools -> Power/Speed Calibration...`, `Tools -> Camera Settings...`, and `Insert -> Mathematical Shape...`.
- **About**: Open `Help -> About GRBL Burn'Em...` for version and project info.

## Project Structure

- **`Data/`**: Core models (`ProjectState`, `LaserObject`), command history (Undo/Redo), G-code generators & rasterizer, SVG/PDF/JSON I/O, NFP nesting engine (`Geometry/`), serial communication, and OpenGL rendering.
- **`Controls/`**: `WorkbenchControl` interactive canvas and custom UI controls.
- **`Forms/`**: Application dialogs (`OptionsForm`, `NestingForm`, `PowerSpeedCalibrationForm`, `MathShapeForm`, `GridArrayForm`, `DebugCodeForm`, `AboutForm`, and camera calibration/scan windows), alongside `MainForm*.cs` in the root.
- **`Tools/`**: Canvas interaction states (`ToolManager`).
- **`Emulator/`**: Virtual GRBL controller and camera emulator.
- **`Tests/`**: Automated unit and integration tests.

## Known Issues

- **OpenGL**: Rendering behavior can vary depending on GPU drivers.
- **G-Code Compatibility**: Primarily verified on GRBL 1.1 hardware (Comgrow Z1 Pro); other firmwares/profiles have limited testing.
- **Text Rendering**: Text layout and rendering still have rough edges in complex cases.
- **Camera & Vector Importers**: Camera workflows remain under active development, and custom SVG/PDF importers cover a practical subset rather than the full specs.

## License

MIT License — see [LICENSE](LICENSE) for details.
