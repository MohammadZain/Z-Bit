# Zainypix - Pixel Editor
## Product Requirements & Feature Specification

**Product:** Zainypix - Pixel Editor<br>
**Product type:** Desktop pixel-art editor  
**Primary purpose:** Create, edit, organize, preview, save, and export static and animated pixel-art sprites.  
**Signature feature:** A configurable isometric grid with custom tile dimensions, subdivisions, and accurate snapping.

---

## 1. Product vision

Zainypix - Pixel Editor is a desktop pixel-art editor for game-asset creation. It should support both ordinary pixel-art workflows and precise isometric asset production. Users can create non-animated sprites or frame-based animations, configure an isometric project to match their game's tile dimensions, and export artwork without editor guides appearing in the final image.

The editor should feel familiar to users of professional image editors: a large central canvas, tool panels, layers, preview, timeline, zoom controls, and reliable local file handling. Navigation must be comfortable on large canvases, including precise zooming and panning without changing the artwork's actual pixel coordinates.

## 2. Core goals

1. Provide a professional desktop editing layout based on the supplied editor-window reference.
2. Support static sprites and frame-based animations.
3. Provide standard and isometric project modes.
4. Allow custom isometric tile width and height, including ratios other than 2:1.
5. Visualize an isometric grid mathematically and accurately at every zoom level.
6. Allow configurable grid subdivisions inside each isometric tile.
7. Provide Photoshop-like canvas zoom and pan navigation.
8. Provide a local computer file workflow for creating, opening, saving, and saving-as native projects.
9. Export individual PNGs and quickly export all animation frames as separate PNG files using their exact frame names.
10. Provide onion-skin visualization for frame-by-frame animation.
11. Keep artwork, grid guides, selection overlays, onion skin, and project metadata separate.

### 2.1 Keyboard shortcut preferences

The editor provides a searchable **Edit > Keyboard Shortcuts** page, also available from
**Edit > Preferences > Keyboard Shortcuts**. Changes are validated for reserved keys and
context-aware conflicts, then saved separately from artwork in
`%LocalAppData%\Zainypix\keyboard-shortcuts.json`. The initial tool bindings are **B** for Pencil,
**E** for Eraser, **G** for Fill, **V** for Move, and **Z** for Zoom.

Pencil and Eraser share a 1-pixel square brush by default. Their crosshair cursor outlines the
brush footprint; press **]** to grow it and **[** to shrink it, up to 64 pixels.
While Pencil is selected, hold **Alt** to temporarily use the Eyedropper; Zainypix consumes that
modifier during the temporary switch so it does not activate the File menu. Releasing Alt restores Pencil.

Portable backups use the `.zbitkeys` extension and contain versioned, human-readable JSON.
Each binding records a stable command ID, its context, and modifier/key tokens:

```json
{
  "format": "zbit-shortcuts",
  "formatVersion": 1,
  "app": "Zainypix - Pixel Editor",
  "profile": "Custom",
  "createdAt": "2026-01-01T00:00:00+00:00",
  "bindings": [
    { "command": "file.save", "context": "global", "keys": ["Ctrl", "S"] }
  ]
}
```

Backups can be imported from the shortcuts page or File menu. The editor validates and previews
the selected file before replacing the active bindings; invalid imports leave the current setup
unchanged. Export confirms the final full path, asks before overwriting, and offers a Copy Path
action after a successful save.

## 3. Main editor layout

Use the supplied screenshot as the default workspace reference. The layout should be clean, dark-themed, and optimized for desktop use. Panels should be resizable and collapsible; docking can be supported where practical.

### 3.1 Top menu bar

- **File:** New, Open, Open Recent, Save, Save As, Save All (if multiple documents are supported), Export, Export All Frames, Close.
- **Edit:** Undo, Redo, Cut, Copy, Paste, Preferences.
- **Sprite:** Sprite Size, Canvas Size, Resize, Crop, Rotate, Flip.
- **Layer:** New, Duplicate, Delete, Merge, Reorder.
- **Frame:** Add, Duplicate, Delete, Rename, Move, Frame Properties.
- **Select:** Select All, Deselect, Invert Selection, selection options.
- **View:** Zoom In, Zoom Out, 100% / Actual Pixels, Fit Canvas, Grid Visibility, Pixel Grid, Isometric Grid, Onion Skin, Workspace Preferences, Reset Workspace.
- **Project:** Project Settings, Grid Settings, Export Settings.

### 3.2 Quick toolbar

Include quick-access controls for:
- New, Open, Save.
- Undo and Redo.
- Zoom out, zoom percentage/dropdown, and zoom in.
- Fit Canvas and 100% / Actual Pixels.
- Main grid visibility and pixel-grid visibility.
- Isometric grid visibility when the project is in isometric mode.
- Snap mode: Off, Pixel, Tile, or Subdivision.
- Current project grid preset or grid mode.

### 3.3 Left sidebar

**Tools panel:** Pencil, eraser, smudge, eyedropper, fill bucket, line, rectangle, ellipse, selection, move, pan/hand, Crop/Extend, and optional text tool. Smudge blends and drags color from the active layer along the brush path, respects the current selection, and commits each drag as one undoable edit.

**Palette panel:** Bundled Default, PICO-8, DawnBringer 16, Sweetie 16, and Game Boy palettes, plus editable saved palettes and add/remove swatch controls.

**Color panel:** Foreground/background colors, color picker, hexadecimal color input, and swap colors. **Edit > Hue / Saturation** opens a compact adjustment dialog for the active layer (or selected pixels), with live preview and Apply/Cancel; Apply is undoable as one edit.

**Effects menu:** Apply non-destructive Blur, Drop Shadow, Outer Glow, Inner Outline, or Outer Outline to the active layer. Each effect has editable settings, including a custom color where applicable, live preview, and Apply/Remove/Cancel controls. Effect settings persist with the project, participate in undo/redo, and travel with duplicated or copied layers.

### 3.4 Center canvas workspace

- Show every open project in a document tab strip above the editor menu and toolbar. Selecting a tab switches to that project's canvas without closing other projects; each tab has an in-tab 20x20 close icon and prompts before discarding unsaved changes.
- Ctrl+C copies a selected pixel region when a selection exists, or copies the active layer otherwise. Ctrl+V pastes a copied layer as a new layer in the active project, preserving its name, visibility, lock state, opacity, and canvas position.
- Large central canvas with a transparency checkerboard.
- Crisp pixel rendering using nearest-neighbor scaling.
- Canvas zoom and pan navigation.
- Crop/Extend resizes the canvas by dragging any edge or corner; a distinct boundary, shaded crop area, checkerboard extension, and live dimensions preview show the result before it is committed. Enter accepts the active resize, Escape cancels it, and committed changes support undo/redo.
- Optional pixel grid at high zoom.
- Optional standard or isometric project grid.
- Grid origin, axes, guides, and snap feedback.
- Horizontal and vertical scrollbars when the canvas exceeds the viewport.
- Canvas overlays must be visually distinguishable from actual artwork.

### 3.5 Right sidebar

**Preview / Navigator panel:** Show the full sprite without editor overlays by default. Include a 1:1 preview option. Where practical, show a viewport rectangle that can be dragged to pan around a large canvas.

**Layers panel:** Visibility, lock, rename, reorder, duplicate, opacity, delete, and add layer.

**Project / Grid information:** Show the active project mode, tile size, grid divisions, grid origin, and current snap mode. This information may appear in a collapsible panel or status area.

### 3.6 Bottom panel

**Animation timeline:** Frame thumbnails, frame names, playback controls, current frame, frame duration, playback speed, onion-skin toggle, and timeline visibility control.

The timeline should remain available for animated projects and may be collapsed for static-sprite work.

## 4. Project types

When creating a project, the user chooses a project mode. The mode can be changed later without deleting the artwork.

### 4.1 Standard pixel-art project

For ordinary sprites, icons, characters, and objects.

Settings:
- Canvas width and height in pixels.
- Transparent or solid background.
- Optional square pixel grid.
- Optional custom guides.
- Optional snapping to pixels.

### 4.2 Isometric pixel-art project

For isometric game assets and tiles.

Settings:
- Canvas width and height in pixels.
- Isometric tile width in pixels.
- Isometric tile height in pixels.
- Grid origin and offset.
- Grid visualization options.
- Horizontal and vertical subdivision counts.
- Snap behavior.

Do not hard-code the editor to a 2:1 isometric ratio. Offer common 2:1 sizes as presets, but allow users to enter custom width and height values.

## 5. Isometric grid system

This is a signature feature and must be treated as a core editor capability, not a decorative grid overlay.

### 5.1 Custom tile dimensions

Allow the user to enter any valid positive integer tile width and height, for example:
- 64 × 32 px
- 128 × 64 px
- 96 × 48 px
- Any custom width and height

Grid geometry must be generated from the project's tile dimensions. Changing the zoom, panning the viewport, or resizing the application window must not change the grid's position in document pixel coordinates.

### 5.2 Isometric grid visualization

Display diamond-shaped tile boundaries using the configured tile dimensions.

Grid display settings:
- Show / hide isometric grid.
- Grid line color and opacity.
- Major-line thickness.
- Highlight the origin tile.
- Show axis directions.
- Optionally show tile coordinates.
- Reduce visual clutter at low zoom levels by limiting or simplifying visible grid lines.

Grid lines are editor overlays only. They must never be part of the sprite or exported image unless the user explicitly chooses an option to export guides.

### 5.3 Grid origin and alignment

The user can set the grid origin by:
- Entering X and Y pixel coordinates.
- Clicking a point on the canvas.
- Resetting to a defined canvas reference point.

The grid origin must remain stable relative to the document and artwork. Viewport panning must never change the actual grid origin.

### 5.4 Grid divisions / subdivisions

Allow users to divide each isometric tile into smaller equal sections.

Examples:
- 1 × 1: no internal subdivisions.
- 2 × 2: four logical sections.
- 4 × 4: sixteen logical sections.
- 8 × 8: sixty-four logical sections.
- Custom division counts.

Subdivisions must follow the two diagonal directions of the isometric diamond. They must not be drawn as a square grid over the diamond.

Controls:
- Horizontal-direction division count.
- Vertical-direction division count.
- Equal divisions toggle.
- Subdivision visibility toggle, independent of main grid visibility.
- Subdivision line color and opacity.
- Snap to tile boundaries.
- Snap to subdivision intersections.
- Snap to individual pixels.

The user chooses the active snap target: Off, Pixel, Tile, or Subdivision. The editor must make the current snap mode visible in the toolbar or status area.

**Important:** Subdivisions are visual and snapping guides. They do not automatically split the artwork into separate tiles or files.

### 5.5 Grid presets

Include editable presets such as 64 × 32, 128 × 64, and 96 × 48, plus Custom. Presets are shortcuts; users can change their values after selecting one.

## 6. Canvas navigation and zoom

Canvas navigation should feel similar to professional desktop image editors. These controls are essential for working on large sprites and detailed pixel art.

### 6.1 Zoom controls

Provide:
- Zoom In and Zoom Out buttons.
- A zoom percentage field or dropdown in the top toolbar.
- A zoom slider if it fits the toolbar design.
- **100% / Actual Pixels:** Show one document pixel as one screen pixel (subject to display scaling rules).
- **Fit Canvas:** Fit the complete canvas inside the available workspace while preserving aspect ratio.
- Optional presets such as 25%, 50%, 100%, 200%, 400%, and 800%.

### 6.2 Cursor-centered zoom

When the user zooms using the mouse wheel with the configured zoom modifier, zoom toward the pointer position. The document pixel under the pointer should remain under the pointer as zoom changes. This makes it possible to zoom into a precise detail without losing the target location.

Zooming must change only the viewport transform. It must never resize, resample, or otherwise modify the sprite itself.

### 6.3 Canvas panning

Support familiar navigation methods:
- Hold Space and drag to pan using a temporary hand tool.
- Middle-mouse-button drag to pan.
- Select the Pan / Hand tool and drag.
- Use horizontal and vertical scrollbars.
- Drag the viewport rectangle in the Navigator panel, if available.

Panning changes only the visible viewport. It must not move the artwork, grid origin, or document coordinates.

### 6.4 Navigation behavior

- Zoom must remain crisp and use nearest-neighbor display scaling.
- Pan and zoom should remain responsive on large canvases.
- The canvas should not jump unexpectedly when the zoom level changes.
- Zoom and pan should preserve the current editing selection and active tool.
- Mouse-wheel behavior should be configurable where it conflicts with drawing or scrolling.
- Keyboard shortcuts should be configurable; sensible defaults should be provided.

## 7. Drawing and editing tools

Minimum tools for the first usable version:
- **Pencil:** Draw individual pixels.
- **Eraser:** Erase pixels to transparency.
- **Eyedropper:** Sample a color from artwork.
- **Fill Bucket:** Fill a contiguous area.
- **Line:** Draw straight pixel lines.
- **Rectangle:** Draw outlined or filled rectangles; press and hold to choose the mode.
- **Ellipse:** Draw outlined or filled ellipses; press and hold to choose the mode.
- **Selection:** Rectangular selection with move and copy support.
- **Move:** Move selected pixels or content according to the active mode.
  When moving a whole layer, pixels outside the canvas remain available until the application closes and can be moved back. They are not saved or exported. Selected regions remain constrained to the canvas.
- **Pan / Hand:** Move around the canvas without changing artwork.

Pixel-art behavior:
- Drawing aligns to document pixels.
- Zooming uses nearest-neighbor rendering so pixel edges stay crisp.
- No blur or smoothing is applied by default.
- Undo and redo cover drawing operations and common editing actions.
- Tool previews and selection outlines remain separate from saved artwork until committed.

## 8. Layers

Support multiple layers per sprite.

Layer operations:
- Add, rename, duplicate, delete.
- Reorder layers.
- Toggle visibility.
- Lock / unlock.
- Adjust opacity.
- Merge selected layers.

Grid overlays, guides, selection outlines, onion-skin images, and other editor-only overlays must remain separate from artwork layers. They must not accidentally become part of exported images.

## 9. Animation system

Zainypix must support both static and animated sprites.

### 9.1 Static sprites

A project with one frame can be used as a non-animated sprite. It can be saved as a native Zainypix project and exported as a PNG.

### 9.2 Frame timeline

Animation features:
- Add frame.
- Duplicate frame.
- Delete frame.
- Reorder frames.
- Rename frames.
- Copy and paste frame contents.
- Set each frame's duration in milliseconds.
- Preview animation.
- Loop playback.
- Set preview playback speed.
- Navigate to previous and next frames.

Each frame must remain independently editable. A consistent layer structure across frames is preferred, while each frame's artwork content remains independent.

### 9.3 Onion skin

Provide an Onion Skin option for frame-based animation.

Required behavior:
- Toggle onion skin on and off from the timeline and/or View menu.
- Show previous frames as faint overlays while editing the current frame.
- Optionally show upcoming frames as faint overlays.
- Configure how many neighboring frames are visible.
- Configure opacity and tint colors for previous and next frames so they can be distinguished.
- The current frame remains visually dominant and fully editable.
- Update onion-skin overlays when the user changes the current frame.

Onion-skin images are editor-only visual references. They must not be merged into the current frame, saved as artwork, or included in PNG, GIF, or sprite-sheet exports.

### 9.4 Animation preview

- Play / pause.
- Previous / next frame.
- Loop toggle.
- FPS or frame-duration display.
- Preview without grid, selection, onion skin, or other editor overlays.

## 10. Local project files and save system

Zainypix must provide a normal desktop file workflow similar to Photoshop and other professional creative applications. Users must control where their project files are stored on their own computer.

### 10.1 Native project file

Use a dedicated Zainypix project file extension, proposed as **`.zbit`**. The project file must preserve:
- Canvas dimensions and color/transparency information.
- Project mode (standard or isometric).
- Isometric tile width and height.
- Grid origin and offsets.
- Grid divisions and visualization preferences.
- Snap settings.
- Artwork layers and their visibility, lock, opacity, and order.
- Animation frames, frame names, and frame durations.
- Palette data where applicable.
- Relevant project-level preferences.

The native format must be versioned so future Zainypix releases can safely identify and migrate older projects. Saving the native project must not flatten its layers or animation.

### 10.2 File operations

- **New:** Create a project and choose its dimensions and project mode.
- **Open:** Open an existing `.zbit` project using the operating system file dialog.
- **Open Recent:** Quickly reopen recently used projects.
- Keep multiple open projects available as tabs so users can switch between canvases without closing or reopening files. Each tab can be closed independently, with unsaved changes protected by a save prompt.
- Allow selected pixel artwork or the active layer to be copied from one tab and pasted into another using Ctrl+C and Ctrl+V.
- **Save:** Save changes to the current project path.
- **Save As:** Choose a new name and/or location through the operating system file dialog.
- **Export:** Export image files separately from the native project.
- **Close:** Prompt to save if there are unsaved changes.

Users should be able to browse folders, choose a filename, and select a destination on their local computer. The application must not require cloud storage or an online account for ordinary saving and exporting.

### 10.3 Save behavior and safeguards

- `Ctrl + S` (or the platform-equivalent shortcut) saves the current project.
- `Ctrl + Shift + S` opens Save As.
- The window title displays the project filename and an unsaved-change marker when the project has pending edits.
- Saving should update the project's saved state only after the write succeeds.
- Warn before closing or opening another project when unsaved changes would be lost.
- If a new project has never been saved, Save should open Save As and request a location and filename.
- Provide autosave and crash-recovery support after the core save workflow is stable.
- Recovery is offered automatically only for autosaves from crashed sessions. Use **Recover Autosaves...** on the project screen to access deferred or older autosaves.
- Avoid silently overwriting an existing project during Save As; show the standard overwrite confirmation.

### 10.4 Save versus export

Saving writes the editable `.zbit` project with its layers, frames, grid configuration, and project information intact. Exporting creates flattened image deliverables such as PNG files, GIFs, or sprite sheets. These actions must remain clearly separate in the UI.

## 11. Export system

Exporting must be quick and predictable. Normal exports must contain only artwork, not editor overlays.

### 11.1 PNG export

Support:
- Export current static sprite or current animation frame as PNG.
- Preserve transparency when present.
- Optionally export against a chosen solid background.
- Choose output dimensions or integer scale multiplier.
- Use nearest-neighbor scaling for enlarged pixel-art exports.
- Choose the destination folder and filename using a standard file dialog.

### 11.2 Export all frames as individual PNG files

Provide a one-action **Export All Frames as PNG** command in the File menu and/or timeline context menu.

Required behavior:
- Export every animation frame as its own PNG file in one batch operation.
- Allow the user to choose one destination folder.
- Use each frame's name as the exact output filename, appending the `.png` extension.
- Do not automatically add a sprite-name prefix, frame number, or other text to a frame that already has a name.
- Preserve the frame-name spelling and capitalization. Apply only the minimum filename-safe handling required by the operating system, and inform the user if a name cannot be used unchanged.
- If frames have duplicate names, show a clear conflict prompt before exporting. Do not silently overwrite or rename files.
- If a frame has no custom name, use a predictable default such as `Frame 001.png`, `Frame 002.png`, and so on.
- Show export progress and report success or any files that could not be written.

Also consider a batch-export dialog for selecting a frame range and configuring scale/background settings. The one-action export-all command should remain easy to access.

### 11.3 Animated and sheet export

In addition to PNG frame export, support:
- GIF export.
- Sprite-sheet PNG export.
- A metadata file describing frame dimensions, frame names/order, and frame durations.

Export settings should allow integer scaling with nearest-neighbor filtering. Grid lines, subdivisions, selection borders, cursor previews, onion skin, and editor guides must be excluded by default.

## 12. Important interaction rules

- Grid visibility must not affect exported artwork.
- Zoom changes only the viewport, not sprite dimensions or pixel data.
- Zooming toward the cursor keeps the pointed-at document location stable.
- Panning does not alter artwork coordinates or grid origin.
- Switching between standard and isometric modes must not destroy artwork.
- Changing tile dimensions updates the grid overlay immediately.
- Subdivision lines remain mathematically aligned with their parent tile.
- Snap behavior is explicit and visible.
- The Preview panel shows the artwork without editor overlays by default.
- Preview zoom changes only the preview viewport; mouse-wheel zoom anchors to the pointer and dragging pans the view.
- Onion skin is a visual aid only and never becomes part of a frame's artwork.
- Saving a project preserves editable layers and frames; exporting creates separate output files.
- Batch PNG export uses frame names as filenames and handles duplicate-name conflicts safely.

## 13. Suggested development phases

### Phase 1 — Editor foundation and navigation

- Main window and screenshot-inspired panel layout.
- Canvas rendering with transparency checkerboard.
- Zoom in/out, zoom percentage, 100%, Fit Canvas.
- Cursor-centered zoom.
- Space-drag and middle-button pan.
- Scrollbars and hand tool.
- Pencil, eraser, eyedropper.
- Color selection.
- Undo / redo.
- Basic local `.zbit` save and open workflow.

**Milestone:** Create a static sprite, navigate a large canvas comfortably, save it locally, close Zainypix, and reopen the project with artwork intact.

### Phase 2 — Layers and static PNG export

- Layer panel and layer operations.
- Selection and basic shape tools.
- PNG export with transparency.
- Save As and recent-project workflow.
- Palette saving.

**Milestone:** Create a layered sprite, save the editable project, and export a clean PNG.

### Phase 3 — Isometric project mode

- Project setup dialog.
- Custom tile width and height.
- Mathematical diamond-grid rendering.
- Grid origin and offsets.
- Grid visibility and styling.
- Pixel-perfect zoom behavior.

**Milestone:** A custom isometric grid stays aligned while drawing, zooming, and panning.

### Phase 4 — Grid subdivisions and snapping

- Equal and custom subdivisions.
- Independent subdivision visibility.
- Tile and subdivision snapping.
- Pixel snapping.
- Grid presets.

**Milestone:** Draw accurately within a tile and its smaller sections.

### Phase 5 — Animation and onion skin

- Frame timeline and frame thumbnails.
- Frame naming and frame durations.
- Frame editing and playback preview.
- Onion skin for previous and next frames.
- GIF and sprite-sheet export.
- Export All Frames as PNG using exact frame names.

**Milestone:** Create, preview, save, reopen, and export a frame-based animation, including a batch of individually named PNG frames.

### Phase 6 — Polish and reliability

- Dockable panels and workspace preferences.
- Autosave and crash recovery.
- Configurable keyboard shortcuts.
- Better selection and transform tools.
- Export progress and conflict handling.
- Performance and usability improvements.

## 14. MVP acceptance checklist

- [ ] Create and save a standard pixel-art project locally as a `.zbit` file.
- [ ] Open an existing `.zbit` file from any user-selected folder.
- [ ] Save and Save As using normal desktop file dialogs.
- [ ] Show an unsaved-change indicator and warn before losing edits.
- [ ] Draw and erase pixels on a transparent canvas.
- [ ] Undo and redo drawing operations.
- [ ] Zoom in and out using toolbar controls and shortcuts.
- [ ] Zoom toward the mouse pointer without losing the target location.
- [ ] Use Space-drag, middle-mouse drag, and the hand tool to pan.
- [ ] Use 100% / Actual Pixels and Fit Canvas commands.
- [ ] Keep pixel edges crisp at all zoom levels.
- [ ] Create and manage basic layers.
- [ ] Create an isometric project with custom tile width and height.
- [ ] Display a correctly aligned diamond grid.
- [ ] Set the grid origin.
- [ ] Divide tiles into configurable subdivisions.
- [ ] Toggle main grid and subdivision visibility independently.
- [ ] Snap to pixels, tile boundaries, or subdivisions.
- [ ] Confirm grid overlays never appear in normal exports.
- [ ] Export the current sprite/frame as a transparent PNG.
- [ ] Create, rename, reorder, and edit multiple animation frames.
- [ ] Enable and configure onion skin for neighboring frames.
- [ ] Save and reopen animation projects with frames intact.
- [ ] Export every frame as a separate PNG in one action.
- [ ] Preserve each named frame as its exact filename with `.png` appended.
- [ ] Detect duplicate frame names before batch export and avoid silent overwrites.
- [ ] Export an animation as GIF or sprite sheet.

## 15. Recommended technical design principles

- Keep artwork in document pixel coordinates.
- Keep viewport zoom and pan in a separate view transform.
- Keep the canvas coordinate system independent from window size and display zoom.
- Zoom around the cursor by preserving the document coordinate beneath the pointer.
- Render grids, guides, selection borders, and onion skin as editor overlays separate from sprite pixels.
- Use nearest-neighbor scaling for pixel-art display and export.
- Use one shared grid model for visualization, snapping, and coordinate conversion. Do not implement these as unrelated systems.
- Keep animation frames and layers in the document model, not in UI widgets.
- Keep frame names as project data so batch export can use them reliably.
- Keep local file serialization separate from PNG/GIF/sprite-sheet export.
- Version the native project format from the first save implementation.
- Use safe file writing so an interrupted save is less likely to corrupt the last successfully saved project.

## 16. Scope boundaries

Do not make the first version a full illustration suite. Prioritize reliable pixel drawing, intuitive zoom and pan, local project saving, and the isometric grid workflow.

Features such as advanced brushes, tilemap editing, automatic tile slicing, palette ramps, scripting, and multi-user collaboration can be considered after the core editor is stable. Onion skin, frame naming, and batch PNG export are not optional stretch ideas; they are part of the required animation workflow described in this specification.

---

**Product name:** Zainypix - Pixel Editor<br>
**Primary purpose:** Static and animated pixel-art sprite creation  
**Signature feature:** Configurable isometric project grids with custom tile dimensions, subdivisions, and snapping  
**Navigation standard:** Professional zoom, cursor-centered zoom, and canvas pan controls  
**File workflow:** Local editable `.zbit` projects plus separate image export  
**Animation workflow:** Frame timeline, onion skin, GIF/sprite-sheet export, and batch PNG frame export
