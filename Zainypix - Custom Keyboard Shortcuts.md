# Zainypix - Custom Keyboard Shortcuts System
## Feature Specification & Implementation Plan

**Product:** Zainypix - Pixel Editor<br>
**Feature:** Custom Keyboard Shortcuts and Local Backup / Restore  
**Document type:** Product requirements and technical behavior specification

---

## 1. Purpose

Zainypix must allow users to customize keyboard shortcuts for editor commands. Users should be able to change a shortcut, remove a shortcut, restore the default bindings, and save a portable shortcut backup file on their computer.

The important requirement is that users must know and confirm the exact local file path before Zainypix writes the portable backup. If their shortcuts are later lost, they can select that file and restore their custom shortcut setup.

Shortcut settings must be independent of individual artwork projects. Opening a different sprite or animation must not unexpectedly change the user's keyboard shortcuts.

## 2. Main goals

1. Provide a dedicated **Keyboard Shortcuts** settings page.
2. Allow users to search for commands and assign new key combinations.
3. Support common modifier keys: Ctrl, Shift, Alt, and the platform's Command key where applicable.
4. Detect shortcut conflicts before saving a change.
5. Support clearing a binding and restoring default bindings.
6. Automatically persist the active shortcut configuration locally.
7. Allow users to export a portable shortcut backup file to a location they choose.
8. Show and confirm the full destination path before writing the backup file.
9. Allow users to import a backup file and restore their shortcuts.
10. Validate imported files and preserve the user's current shortcut configuration if an import fails.

## 3. Where users find the feature

Add a command under:

`Edit > Keyboard Shortcuts`

Also make it available under:

`Edit > Preferences > Keyboard Shortcuts`

The dedicated settings page should be accessible with a default shortcut, if one is assigned and has not been changed.

## 4. Keyboard Shortcuts settings window

Use the existing Zainypix visual language:
- Dark charcoal / purple background.
- Light text.
- Blue selection and active-control states.
- Compact rectangular buttons.
- Thin separators and clear section headings.

Suggested layout:

### Header
- Title: `Keyboard Shortcuts`
- Short description: `Customize commands and manage shortcut backups.`
- Search field.
- Active shortcut profile selector, if profiles are supported.

### Main command list

Use a searchable table with these columns:

| Column | Purpose |
|---|---|
| Category | File, Edit, Tools, View, Canvas, Layers, Frames, Animation, Grid, Export |
| Command | Human-readable command name |
| Shortcut | Current key combination |
| Action | Edit, clear, or restore this command |

Selecting a command opens a key-capture control.

### Footer actions
- `Restore Defaults`
- `Import Shortcuts`
- `Export / Backup Shortcuts`
- `Apply` or `Done`

Changes should be validated before they are applied. Do not silently replace an existing shortcut.

## 5. Assigning a custom shortcut

### User flow

1. User opens Keyboard Shortcuts.
2. User searches for a command or selects a category.
3. User selects the command's shortcut field or presses `Change`.
4. Zainypix displays `Press the new shortcut...`.
5. User presses the desired key combination.
6. Zainypix displays the captured combination.
7. Zainypix checks for conflicts and reserved combinations.
8. If valid, the user confirms the assignment.
9. Zainypix applies the new binding and saves the active shortcut configuration locally.

### Supported key combinations

At minimum, support:
- A–Z.
- 0–9.
- Function keys.
- Arrow keys.
- Home, End, Page Up, Page Down.
- Insert and Delete.
- Escape, Tab, Enter, and Space where appropriate.
- Common punctuation keys.
- Ctrl, Shift, Alt.
- Command on platforms that use it.

A shortcut may contain one or more modifier keys plus a primary key. The UI should display shortcuts using the user's platform conventions, for example `Ctrl + S` on Windows/Linux and `⌘ + S` on macOS.

Do not treat a modifier key pressed alone as a complete shortcut.

### Key capture behavior

- Ignore accidental modifier-only input.
- Show the captured combination before applying it.
- Provide `Cancel` and `Clear Shortcut`.
- Prevent the settings window's own navigation shortcuts from accidentally changing a binding while capture is active.
- Provide a clear message when a key cannot be used.
- Avoid accepting a shortcut that is already reserved by the operating system or is unsafe for reliable application use.

## 6. Shortcut categories and command registry

Every shortcut must point to a registered Zainypix command, not directly to a UI button or an arbitrary code callback.

Suggested categories and commands include:

### File
- New Project.
- Open Project.
- Save Project.
- Save Project As.
- Close Project.
- Export PNG.
- Export All Frames.
- Import Shortcuts.
- Export Shortcut Backup.

### Edit
- Undo.
- Redo.
- Cut.
- Copy.
- Paste.
- Delete.
- Select All.
- Deselect.
- Preferences.
- Keyboard Shortcuts.

### Tools
- Pencil.
- Eraser.
- Eyedropper.
- Fill Bucket.
- Line.
- Rectangle.
- Ellipse.
- Selection.
- Move.
- Hand / Pan.

### View and canvas
- Zoom In.
- Zoom Out.
- Zoom to 100%.
- Fit Canvas.
- Toggle Pixel Grid.
- Toggle Main Grid.
- Toggle Isometric Grid.
- Toggle Guides.
- Reset Canvas View.

### Layers
- New Layer.
- Duplicate Layer.
- Delete Layer.
- Move Layer Up.
- Move Layer Down.
- Toggle Layer Visibility.

### Frames and animation
- Add Frame.
- Duplicate Frame.
- Delete Frame.
- Previous Frame.
- Next Frame.
- Play / Pause.
- Toggle Onion Skin.
- Export Current Frame.
- Export All Frames.

### Isometric grid
- Toggle Tile Grid.
- Toggle Subdivision Grid.
- Cycle Snap Mode.
- Snap to Pixel.
- Snap to Tile.
- Snap to Subdivision.

The command registry should be the source of truth for command names, categories, default shortcuts, context, and availability.

## 7. Shortcut contexts

The same key combination can be useful for different commands in different contexts, but ambiguity must be avoided.

Support defined contexts such as:
- **Global:** Available throughout Zainypix.
- **Canvas:** Active when the canvas has focus.
- **Timeline:** Active when the animation timeline has focus.
- **Text Input:** Normal typing behavior takes priority.
- **Shortcut Capture:** Only the key-capture control handles the input.

Rules:
- A global shortcut takes priority only when it does not interrupt normal text entry.
- Canvas-specific shortcuts must not trigger while the user is typing in a text field.
- Timeline shortcuts should work when the timeline has focus.
- If two commands in the same effective context use the same key combination, show a conflict.
- Context-specific duplicates may be allowed only when Zainypix can determine the active context unambiguously.
- Display the context beside a command when it affects where the shortcut works.

## 8. Conflict detection and validation

Zainypix must check a proposed shortcut before applying it.

When a conflict is found, show:
- The new command.
- The command that already uses the shortcut.
- The context of each command.
- Options to cancel or replace the existing binding.

Never silently assign one shortcut to two conflicting commands.

Also validate imported shortcut files. Invalid entries should be reported with the command name and reason.

Possible validation messages:
- `This shortcut is already assigned to Save Project.`
- `This key combination is reserved.`
- `This shortcut cannot be used while text input is active.`
- `The imported file contains an unknown command.`
- `The shortcut file version is not supported.`

A failed assignment must leave the previous shortcut unchanged.

## 9. Default shortcuts

Provide sensible defaults. The following are suggested starting bindings, not permanent or unchangeable assignments.

| Command | Suggested default |
|---|---|
| New Project | `Ctrl + N` |
| Open Project | `Ctrl + O` |
| Save Project | `Ctrl + S` |
| Save Project As | `Ctrl + Shift + S` |
| Undo | `Ctrl + Z` |
| Redo | `Ctrl + Y` |
| Cut | `Ctrl + X` |
| Copy | `Ctrl + C` |
| Paste | `Ctrl + V` |
| Select All | `Ctrl + A` |
| Zoom In | `Ctrl + +` |
| Zoom Out | `Ctrl + -` |
| Fit Canvas | `Ctrl + 0` |
| Zoom to 100% | `Ctrl + 1` |
| Play / Pause | `Enter` when timeline context is active |
| Temporary Canvas Pan | Hold `Space` and drag |
| Pencil Tool | `B` |
| Eraser Tool | `E` |
| Eyedropper | `I` |
| Fill Bucket | `G` |
| Selection Tool | `M` |
| Hand / Pan Tool | `H` |
| Toggle Isometric Grid | No default required; user-configurable |
| Toggle Onion Skin | No default required; user-configurable |

Default assignments should be reviewed against actual platform behavior and the final command list during implementation. Users must always be able to customize supported bindings.

## 10. Local shortcut persistence

There are two separate forms of storage.

### 10.1 Active application settings

Zainypix must automatically save the currently active shortcut configuration to its normal local application settings location whenever the user confirms a valid change.

This is the working configuration used the next time Zainypix launches.

The settings location should follow the operating system's standard per-user application-data location. Do not hard-code one Windows-only path into the application.

The shortcut settings must:
- Persist after the application closes.
- Load at startup.
- Be separate from `.zbit` artwork project files.
- Be safely written so an interrupted save does not corrupt the last valid configuration.
- Fall back to default shortcuts if the settings file is missing or invalid, while showing a clear warning where appropriate.

### 10.2 Portable shortcut backup file

Users must be able to create a separate backup file and save it anywhere they choose on their local computer.

Suggested default filename:

`Zainypix-Keyboard-Shortcuts.zbitkeys`

Suggested file extension:

`.zbitkeys`

The backup file should contain the user's shortcut profile in a documented, versioned JSON structure. It should not contain executable code.

The backup file is intended to be copied to another folder, external drive, or another computer and imported later.

## 11. Confirming the backup file path

This is a required part of the feature.

When the user selects `Export / Backup Shortcuts`:

1. Open the operating system's Save File dialog.
2. Suggest the filename `Zainypix-Keyboard-Shortcuts.zbitkeys`.
3. Allow the user to choose a folder and change the filename.
4. Show the final full destination path before writing the file.
5. Ask the user to confirm: `Save shortcut backup to this location?`
6. Only write the file after the user confirms.
7. Show a success message containing the saved filename and full path.

Example confirmation:

```text
Save shortcut backup to this location?

C:\Users\User\Documents\Zainypix Backups\Zainypix-Keyboard-Shortcuts.zbitkeys

[Cancel] [Confirm Save]
```

The example path is illustrative only. Zainypix must use the actual path selected by the user; it must never assume or invent a user directory.

### File safety rules

- If the destination file already exists, ask before overwriting it.
- If the folder does not exist or cannot be written, show the reason and let the user choose another location.
- If the user cancels the dialog or confirmation, do not write a file.
- Do not report success until the file has been written successfully.
- After saving, remember the last-used backup folder as a convenience, but still show the selected path in future save confirmations.
- Provide a `Copy Path` action after a successful save.

## 12. Restoring shortcuts from a backup

Add `Import Shortcuts` to the Keyboard Shortcuts page and File menu.

### Restore flow

1. User selects `Import Shortcuts`.
2. Open a file picker filtered for `.zbitkeys` files, with an option to show all files.
3. User selects a backup file.
4. Zainypix reads and validates the file without changing the active configuration.
5. Show a summary:
   - Backup profile name.
   - Number of shortcuts included.
   - Number of commands recognized.
   - Unknown or invalid entries, if any.
6. Ask whether to replace the current shortcut setup.
7. Apply the imported shortcuts only after confirmation.
8. Automatically save the restored configuration to the active application settings.
9. Show a success message.

Default restore behavior should be **Replace Current Shortcuts** so the backup restores the saved setup exactly.

A future advanced option may support merging imported shortcuts with the current setup. If merge is supported, conflicts must be shown and resolved before applying.

### Failed restore behavior

- Do not partially apply an invalid file.
- Do not delete the user's current settings if the import fails.
- Explain what is wrong with the backup file.
- Keep the default shortcut set available as a recovery option.

## 13. Restore defaults

Provide a `Restore Defaults` button.

When selected:
1. Explain that custom bindings will be replaced by Zainypix's default shortcuts.
2. Offer Cancel and Restore Defaults.
3. Apply the default map only after confirmation.
4. Save the resulting active configuration locally.
5. Keep any portable `.zbitkeys` backup files untouched.

Restoring defaults must not delete the user's backup files.

## 14. Optional shortcut profiles

Profiles can be added after the first usable shortcut editor is complete.

Potential profiles:
- Default.
- Pixel Art Editing.
- Animation.
- Custom.

A profile contains a complete set of command bindings. Switching profiles should ask before discarding unsaved changes, though valid changes should normally be saved automatically.

Profiles must be included in the portable backup file if the user chooses to export all profiles.

For the first MVP, a single active profile is sufficient. The file format should be designed so multiple profiles can be added later without breaking older backups.

## 15. Backup file format

Use a human-readable JSON payload stored with the `.zbitkeys` extension.

Example structure:

```json
{
  "format": "zbit-shortcuts",
  "formatVersion": 1,
  "app": "Zainypix - Pixel Editor",
  "profile": "Custom",
  "createdAt": "2026-12-05T00:00:00Z",
  "bindings": [
    {
      "command": "file.save",
      "context": "global",
      "keys": ["Ctrl", "S"]
    },
    {
      "command": "canvas.zoomIn",
      "context": "canvas",
      "keys": ["Ctrl", "+"]
    },
    {
      "command": "animation.toggleOnionSkin",
      "context": "timeline",
      "keys": ["Shift", "O"]
    }
  ]
}
```

This is an illustrative schema. The implementation must use one consistent key naming system and validate all values.

### Format requirements

- Include a format identifier and version.
- Store stable command IDs, not visible menu labels.
- Store shortcut context.
- Store key combinations in a predictable order.
- Do not store executable scripts or arbitrary callbacks.
- Unknown command IDs must be ignored or reported safely.
- Preserve forward compatibility where practical.
- Allow Zainypix to migrate older supported versions to the current format.

## 16. Reliability and data protection

- Write settings using a safe temporary-file-then-replace approach where supported.
- Keep the previous valid settings until the new settings file has been written successfully.
- Consider keeping one previous version of the active settings as an automatic recovery copy.
- Never overwrite a portable backup without explicit confirmation.
- Never delete a portable backup when restoring defaults.
- Do not upload shortcut settings to a server or cloud service as part of this feature.
- Imported files must be treated as data only. Never execute their contents.
- Show clear error messages for invalid paths, permission problems, corrupted files, and unsupported versions.

## 17. Development phases

### Phase 1 — Shortcut command system
- Create a central command registry.
- Define command IDs, categories, contexts, and default bindings.
- Implement keyboard event routing.
- Support platform-aware modifier display.

**Milestone:** Default shortcuts work consistently across the editor.

### Phase 2 — Custom shortcut editor
- Build the Keyboard Shortcuts settings page.
- Add search and category filters.
- Add key-capture controls.
- Add clear and edit actions.
- Implement conflict and reserved-key detection.

**Milestone:** A user can customize, validate, and use shortcuts.

### Phase 3 — Automatic local persistence
- Store the active shortcut configuration in local application settings.
- Load settings at startup.
- Save after confirmed changes.
- Add safe-write and recovery behavior.

**Milestone:** Custom shortcuts survive application restarts.

### Phase 4 — Portable backup and path confirmation
- Add Save File dialog.
- Suggest `.zbitkeys` filename.
- Display and confirm the full destination path.
- Write a versioned shortcut backup.
- Handle overwrite and permission errors.

**Milestone:** A user can save a portable shortcut file to a confirmed local path.

### Phase 5 — Restore and recovery
- Add import file picker.
- Parse and validate backup files.
- Preview backup contents.
- Confirm replacement.
- Apply and persist restored shortcuts.

**Milestone:** A user can restore their custom shortcuts from a previously saved file.

### Phase 6 — Profiles and polish
- Add optional multiple profiles.
- Add profile export/import.
- Improve search, shortcut display, and error messages.
- Add settings recovery tools.

**Milestone:** Shortcut management is reliable and convenient for long-term use.

## 18. MVP acceptance checklist

- [ ] Keyboard Shortcuts page is accessible from the Edit menu.
- [ ] Commands are organized by category.
- [ ] Users can search for commands.
- [ ] Users can assign key combinations.
- [ ] Users can clear a shortcut.
- [ ] Modifier keys are supported.
- [ ] Platform-specific modifier display is supported.
- [ ] Conflicts are detected before a change is applied.
- [ ] Context-specific shortcuts do not interfere with text entry.
- [ ] Restore Defaults works after confirmation.
- [ ] Valid custom changes are saved to local application settings.
- [ ] Shortcuts are restored automatically when Zainypix restarts.
- [ ] Export opens a local Save File dialog.
- [ ] The proposed filename uses the `.zbitkeys` extension.
- [ ] The full selected path is shown before the backup is written.
- [ ] The user must confirm the destination path.
- [ ] Existing files are not overwritten without confirmation.
- [ ] A successful backup shows the actual saved path.
- [ ] Import allows the user to select a `.zbitkeys` file.
- [ ] Imported data is validated before changing active shortcuts.
- [ ] Restore requires confirmation.
- [ ] A failed import leaves the current shortcuts unchanged.
- [ ] The backup file can restore the saved custom shortcut setup.
- [ ] The portable backup remains untouched when restoring defaults.

## 19. Important product decisions

1. **Active settings vs backup file:** Zainypix automatically maintains the active shortcut settings locally. The `.zbitkeys` file is a separate portable backup controlled by the user.
2. **Path confirmation:** Zainypix must show the exact destination path and receive confirmation before writing a portable backup.
3. **No silent conflicts:** A new shortcut cannot silently take a shortcut already used by another command.
4. **Safe restore:** Validate first, preview the result, and only then replace the active configuration.
5. **Project independence:** Keyboard shortcuts belong to the Zainypix application/user configuration, not to individual sprite projects.

---

**Feature name:** Custom Keyboard Shortcuts  
**Portable backup extension:** `.zbitkeys`  
**Suggested backup filename:** `Zainypix-Keyboard-Shortcuts.zbitkeys`<br>
**Primary recovery method:** Import the saved `.zbitkeys` file and confirm replacing the current shortcut configuration
