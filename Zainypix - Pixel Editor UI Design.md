# Zainypix - Pixel Editor
## UI Layout & Visual Design Specification

**Document purpose:** Define the visual layout and appearance of the Zainypix - Pixel Editor desktop interface, based on the supplied “Pixel Art Editor” reference screenshot.

**Design direction:** A compact, professional dark desktop application with a large central drawing canvas, fixed-purpose side panels, and a frame timeline along the bottom.

---

## 1. Design goals

The editor should closely follow the supplied reference layout:

- Use the same charcoal / dark-purple color family.
- Keep the same left-tools, center-canvas, right-preview-and-layers arrangement.
- Keep the animation timeline along the bottom of the main workspace.
- Use compact, square-edged controls with subtle borders.
- Use blue as the primary selection and active-control color.
- Keep the canvas as the visual focus.
- Avoid unnecessary decorative cards, gradients, or large rounded elements.

This document describes the interface appearance and panel arrangement. Product capabilities such as isometric project settings, custom tile sizes, grid subdivisions, onion skinning, local project saving, and PNG export are specified in the main Zainypix product requirements document and should appear in this layout without changing its overall structure.

## 2. Overall window structure

The reference screenshot is approximately **1672 × 941 px**. Treat these proportions as the starting layout, not as a fixed minimum window size.

The application window is divided into six horizontal zones:

1. Window title bar.
2. Open-project tab strip for switching between canvases, with an in-tab 20x20 close icon on each tab.
3. Main menu bar.
4. Quick-access toolbar.
5. Main editing workspace.
6. Bottom animation timeline, aligned beneath the center and right workspace.

The main editing workspace has three columns:

| Region | Approximate width | Contents |
|---|---:|---|
| Left sidebar | 18% | Tools, palette, color controls |
| Center workspace | 63% | Canvas, grid, zoom and pan |
| Right sidebar | 19% | Preview and layers |

The left sidebar extends vertically beside the canvas and timeline. The center and right columns share the available workspace width. The animation timeline sits below the center and right columns, as shown in the reference.

Use draggable splitters between the left sidebar, canvas, and right sidebar where practical. Resizing a panel must not distort the canvas content.

## 3. Color palette

Use the following reference-inspired colors as the initial application theme. The values are approximate samples from the supplied screenshot and may be tuned slightly for readability.

| UI purpose | Color | Hex |
|---|---|---|
| Main window background | Deep charcoal-purple | `#20202E` |
| Menu bar | Muted charcoal | `#303040` |
| Toolbar background | Dark slate-purple | `#272735` |
| Panel background | Charcoal-purple | `#2D2D3D` |
| Secondary panel surface | Dark muted purple | `#2B2A3A` |
| Panel borders / separators | Soft dark gray-purple | `#414151` |
| Main text | Cool near-white | `#E6E6F0` |
| Secondary text | Muted lavender-gray | `#B8B8C8` |
| Primary selection blue | Medium vivid blue | `#2C67CC` |
| Hover blue | Brighter blue | `#367BE8` |
| Canvas checker light | Mid gray-purple | `#606070` |
| Canvas checker dark | Deep gray-purple | `#20222F` |
| Grid lines | Muted gray-purple | `#484757` |

### Color usage rules

- Use the primary blue for selected tools, selected layers, active frames, toggles, and focused controls.
- Keep inactive buttons close to the toolbar or panel background.
- Use subtle one-pixel borders to separate controls.
- Use near-white text for section titles and important values.
- Use muted text for secondary labels and inactive status information.
- Keep the transparency checkerboard neutral so it does not compete with artwork.
- Do not use the primary blue for every icon; reserve it for active states.

## 4. Title bar

The title bar is a thin strip at the very top.

**Left side:**
- Small Zainypix application icon.
- Application title: `Zainypix - Pixel Editor`.
- Current document name may appear after the application name.
- Show an unsaved-change marker when the document has pending changes.

**Right side:**
- Minimize.
- Maximize / restore.
- Close.

The title bar uses the main window background and compact light text.

## 5. Main menu bar

Place the menu directly below the title bar.

Recommended menu order:

`File` · `Edit` · `Effects` · `Sprite` · `Layer` · `Frame` · `Select` · `View` · `Help`

Menu behavior:
- Open menus on click.
- Support keyboard navigation.
- Show keyboard shortcuts beside commands where available.
- Keep menu height and spacing compact, matching the screenshot.
- The Effects menu provides non-destructive Blur, Drop Shadow, Outer Glow, Inner Outline, and Outer Outline controls for the active layer, with live previews and custom effect colors where applicable.

The File menu should contain the local computer file workflow: New, Open, Save, Save As, Recent Projects, Export PNG, Export All Frames, and Exit.

## 6. Quick-access toolbar

Place one horizontal toolbar directly below the menu.

### Left-to-right controls

1. New document.
2. Open document.
3. Save.
4. Separator.
5. Undo.
6. Redo.
7. Separator.
8. Zoom control / zoom menu.
9. Grid visibility toggle.
10. Grid-mode or pixel-perfect dropdown.
11. Additional view / canvas control.

The toolbar should also expose the active project grid mode when useful. For isometric projects, provide quick access to the isometric grid settings without crowding the toolbar.

### Toolbar appearance

- Dark slate-purple background.
- Compact rectangular buttons.
- Thin borders and small gaps between button groups.
- Light monochrome icons.
- Blue active state for toggled controls.
- Short tooltips appear after a 1-second hover, including on icon-only buttons.
- Clear disabled appearance for unavailable actions.

Zoom controls must support the editor's zoom-in, zoom-out, cursor-centered zoom, and fit-canvas behavior. Canvas panning should remain available through the configured mouse and keyboard shortcuts without requiring a permanent toolbar button.

## 7. Left sidebar

The left sidebar is a vertical column with three stacked sections:

1. Tools.
2. Palette.
3. Color.

Each section has a small title at the top and a compact panel menu button on the right. Use subtle separators between sections.

### 7.1 Tools panel

Place the Tools panel at the top of the left sidebar.

Use a compact grid of square icon buttons, following the screenshot's four-column arrangement where the sidebar width allows it.

Required tools:
- Selection.
- Pencil.
- Eraser.
- Fill bucket.
- Eyedropper.
- Zoom.
- Move.
- Rectangle.
- Ellipse.
- Line.
- Text, if supported.
- Hand / canvas pan.
- Additional selection or shape tools as they are implemented.

Tool states:
- Inactive: dark button surface with a light icon.
- Hover: slightly brighter surface.
- Active: blue background with a light icon.
- Disabled: muted icon and surface.

The currently selected tool must be visually obvious.

### 7.2 Palette panel

Place Palette below Tools.

Include:
- A grid of saved color swatches.
- A button to add a color.
- A palette options menu.
- Optional palette load / save commands.

Swatches should be square, evenly spaced, and large enough to identify quickly. Selecting a swatch sets the active drawing color.

### 7.3 Color panel

Place Color below Palette.

Include:
- Large two-dimensional color field.
- Vertical hue strip on its right.
- An **Edit > Hue / Saturation** command that opens a compact modal adjustment dialog for the active layer. Its sliders start neutral (0°, 100%, 100%) and live-preview the whole layer or selected pixels, with Apply/Cancel controls.
- Foreground and background color swatches.
- Swap foreground/background control.
- Hex color input.

The hex field should allow direct entry of a color value. Invalid values should be rejected or corrected without crashing or changing the current valid color.

The color panel should use the same dark border and compact control styling as the screenshot.

## 8. Center canvas workspace

The center workspace is the largest region and must receive the strongest visual priority.

### Canvas background

- Show a checkerboard pattern when the document has transparency.
- Keep the checkerboard behind the artwork.
- Use crisp, non-blurred rendering.
- Do not bake the checkerboard into exported images.

### Canvas navigation

Support familiar desktop-art-editor navigation:
- Mouse-wheel zoom.
- Zoom toward the cursor position.
- Zoom in and zoom out commands.
- Fit Canvas.
- 100% zoom.
- Space + left mouse drag to pan.
- Middle mouse drag to pan.
- Hand tool to pan.
- Horizontal and vertical scrollbars when needed.

Panning the view must never change the artwork's document coordinates or the grid origin.

### Grid display

The workspace should be able to show:
- Pixel grid at high zoom.
- Standard square grid.
- Isometric diamond grid.
- Major tile boundaries.
- Isometric tile subdivisions.
- Guides and origin indicators.

For an isometric project, the grid overlay must use the project's configured tile width, tile height, origin, and subdivision settings. The grid must remain mathematically aligned while zooming and panning.

Grid overlays must remain separate from sprite pixels and must not appear in normal PNG exports.

### Canvas framing

- Keep a visible dark frame around the canvas.
- Use slim scrollbars at the right and bottom edges of the canvas region.
- Do not force the canvas to fill the entire viewport if doing so would distort its aspect ratio.
- Center the canvas when practical, while preserving the user's pan position during ordinary panel changes.

## 9. Right-side panels

Preview remains on the right. Layers is a separate dockable panel immediately to its left by default, so both panels are visible side by side. Each can still be moved or floated separately. The Layers panel should size its list to the visible rows, cap the viewport for large layer stacks, and keep layer actions close below it.

### 9.1 Preview panel

Keep Preview in the rightmost dock by default.

Include:
- Section title.
- Panel options button.
- A framed preview area.
- Checkerboard transparency background.
- Zoom in/out controls, mouse-wheel zoom, drag-to-pan, and fit-to-preview.

The preview should show the current sprite without selection outlines, grid lines, guides, or editing overlays by default.

For animated sprites, the preview may play the animation when playback is enabled. It should also support a static current-frame preview.

### 9.2 Layers panel

Place Layers immediately left of Preview by default, independently dockable.

The top row contains layer actions:
- Add layer.
- Add group / folder, if groups are supported.
- Move layer up.
- Move layer down.
- Duplicate layer.

The layer list should show:
- Visibility toggle.
- Small content thumbnail.
- Layer name.
- Selected-layer highlight.

Layer rows should be compact and vertically stacked. The selected layer uses the primary blue highlight. The active layer should remain obvious without making the whole panel visually bright.

The panel should support scrolling when the document contains more layers than can fit.

## 10. Bottom animation timeline

The timeline occupies the bottom of the center-and-right workspace, matching the reference.

### Header

Show the title `Animation` on the left and a panel menu button on the right.

### Playback and frame controls

Place the control row directly below the header:
- First frame.
- Previous frame.
- Play / pause.
- Next frame.
- Last frame.
- Current frame number.
- Total frame count.
- Playback speed or FPS.
- Speed slider.

Include an onion-skin toggle in this control row or in a compact adjacent animation-options menu. Its active state must be visible.

### Frame strip

Below the control row, display frame thumbnails horizontally.

Each frame cell should:
- Show a thumbnail.
- Show its frame number.
- Use a blue background or border when selected.
- Support selection and reordering.
- Provide context actions such as duplicate and delete.

The timeline should support horizontal scrolling when there are many frames.

### Onion skin

Onion skin is an animation editing aid, not part of exported artwork.

Provide controls for:
- Enable / disable onion skin.
- Show previous frames.
- Show next frames.
- Number of neighboring frames.
- Opacity / strength.
- Tint colors for previous and next frames, if supported.

Neighboring frames should appear as translucent overlays behind or around the current frame's artwork. The current frame must remain visually strongest. Onion-skin overlays must never be included in normal exports.

For static sprites or single-frame documents, onion skin should be disabled or unavailable.

## 11. Panel proportions and resizing

Use the screenshot's composition as the default workspace:

- Left sidebar: approximately 18% of the application width.
- Center canvas: approximately 63% of the workspace width.
- Right sidebar: approximately 19% of the workspace width.
- Timeline: below the center and right columns.
- Left sidebar remains full height alongside the editing workspace.

Allow users to:
- Resize the left sidebar.
- Resize the right sidebar.
- Resize the timeline height.
- Use `Reset Workspace` to restore the default panel arrangement.
- Use Workspace Preferences to change docking locations, not panel visibility.
- Restore the default workspace layout.

Persist the user's panel sizes and collapsed state between launches. The default layout should always be recoverable through a `Reset Workspace` command.

When the application window becomes smaller, preserve the same panel order and allow panels to collapse or scroll rather than letting controls overlap.
Remember the last window size, position, and maximized state. In compact windows, scroll the toolbar and animation controls without hiding the frame strip.

## 12. Interaction and visual consistency

- Use one consistent icon size and button height within each toolbar or panel.
- Keep panel headings aligned.
- Keep margins and gaps consistent.
- Use thin separators rather than heavy outlines.
- Use square or subtly rounded corners; avoid pill-shaped controls.
- Tooltips should explain icon-only controls.
- Keyboard focus must be visible.
- Selected tools, layers, frames, and toggles must use a consistent active-state blue.
- Avoid unnecessary animation in the interface itself.
- Do not let panel resizing alter the document's pixel dimensions.

## 13. Required commands and shortcuts

Suggested default shortcuts:

| Action | Shortcut |
|---|---|
| New | `Ctrl + N` |
| Open | `Ctrl + O` |
| Save | `Ctrl + S` |
| Save As | `Ctrl + Shift + S` |
| Undo | `Ctrl + Z` |
| Redo | `Ctrl + Y` |
| Zoom in | `Ctrl + Plus` |
| Zoom out | `Ctrl + Minus` |
| Fit Canvas | `Ctrl + 0` |
| Actual size / 100% | `Ctrl + 1` |
| Pan temporarily | Hold `Space` + drag |
| Play / pause animation | `Enter` or `Space` when timeline has focus |

Shortcuts should be configurable later. Avoid assigning the same shortcut to conflicting actions in different focus contexts.

## 14. Implementation notes

- Treat the screenshot as the visual reference, not as a source of fixed pixel coordinates.
- Build the interface from resizable panels and splitters.
- Keep the canvas rendering area independent from the UI panels.
- Keep grid visualization in a dedicated overlay renderer.
- Keep timeline thumbnails and preview images separate from the main editing canvas.
- Ensure all UI scaling preserves crisp icons and readable labels.
- Use the same theme tokens throughout the application rather than hard-coding colors separately in each panel.
- Store workspace layout preferences separately from the artwork document.

## 15. Visual acceptance checklist

- [x] Dark charcoal / purple theme matches the reference.
- [x] Title bar and menu bar appear at the top.
- [x] Quick-access toolbar sits below the menu.
- [x] Tools, Palette, and Color are stacked in the left sidebar.
- [x] Large checkerboard canvas occupies the center.
- [x] Layers is independently docked immediately left of Preview.
- [x] Animation timeline sits below the center and right workspace.
- [x] Animation frame thumbnails are arranged horizontally and scroll when needed.
- [x] Selected controls use the same blue accent.
- [ ] Canvas zoom and pan work without changing document coordinates.
- [ ] Pixel and isometric grid overlays remain crisp and correctly aligned.
- [ ] Onion skin is available for multi-frame animation.
- [ ] Timeline frames are selectable and visually distinguishable.
- [ ] Side panels and timeline can be resized.
- [x] Workspace layout can be reset to the reference arrangement.
- [ ] Grid, guides, selection outlines, and onion-skin overlays do not appear in normal PNG exports.

---

**Product:** Zainypix - Pixel Editor<br>
**UI reference:** Supplied Pixel Art Editor screenshot  
**Theme:** Dark charcoal / purple with blue active-state accents  
**Default layout:** Left tools and color panels · Center canvas · Right preview and layers · Bottom animation timeline
