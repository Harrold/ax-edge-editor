# AX Edge Editor

A desktop app (C#, .NET 10, Avalonia) for managing the library and editing programs on a Roland AX-Edge keytar.
Windows first; it also builds and runs on macOS (USB, or Bluetooth paired in macOS) and Linux (USB). The UI is available in English and Czech.

> [!TIP]
> **Using the editor? Start with the [Wiki](https://github.com/andras-k/ax-edge-editor/wiki).** It's the user guide; this README is mostly for developers.
>
> | I want to… | Wiki page |
> |---|---|
> | download the app and start it on Windows or macOS | [Installation](https://github.com/andras-k/ax-edge-editor/wiki/Installation) |
> | connect the AX-Edge over USB or Bluetooth | [Connecting](https://github.com/andras-k/ax-edge-editor/wiki/Connecting) |
> | back up the unit, edit, hear edits live, save, rearrange programs | [First steps](https://github.com/andras-k/ax-edge-editor/wiki/First-steps) |
> | fix a problem or report a bug | [Troubleshooting](https://github.com/andras-k/ax-edge-editor/wiki/Troubleshooting) |

## Structure

- `src/AxEdgeEditor.App` – UI (Avalonia, MVVM with CommunityToolkit.Mvvm), localized texts in `Resources/Strings*.resx`
- `src/AxEdgeEditor.Core` – domain logic: protocol, program model (`ProgramData`), library, backups, virtual AX-Edge, live edit (no UI dependency)
- `src/AxEdgeEditor.Midi` – MIDI ports via DryWetMIDI (WinMM on Windows, CoreMIDI on macOS) or the ALSA sequencer (Linux), Bluetooth LE MIDI via WinRT GATT (Windows)
- `tools/AxEdgeEditor.Probe` – console tool for talking to the AX-Edge (read-only by default; Windows only)
- `tools/AxEdgeEditor.Screenshots` – headless rendering of the screens to PNG (virtual unit only)
- `tools/catalog` – Python scripts that build the effects catalog from the Parameter Guide
- `tests/AxEdgeEditor.Core.Tests` – xUnit tests for Core
- `docs/` – feature list and effects catalog (the Roland PDFs are not part of the repository)

## Download

Builds are on the [Releases](https://github.com/andras-k/ax-edge-editor/releases) page (no .NET installation needed). Step-by-step instructions are in the [Wiki](https://github.com/andras-k/ax-edge-editor/wiki/Installation).

**Windows:** unzip `…-win-x64.zip` and run `AX Edge Editor.exe`. The exe is not code-signed, so Windows SmartScreen may warn the first time – click *More info → Run anyway*.

**macOS:** `…-osx-arm64.zip` for Apple Silicon, `…-osx-x64.zip` for Intel Macs. Unzip it and move *AX Edge Editor* to
*Applications*. The app is signed ad hoc only, not notarized by Apple, so macOS blocks the first start: open it once, then
go to *System Settings → Privacy & Security* and click *Open Anyway* (or run `xattr -dr com.apple.quarantine "/Applications/AX Edge Editor.app"`).
See *Connection* below for USB and Bluetooth on macOS. To run it from source instead, install the .NET 10 SDK and run
`dotnet run --project src/AxEdgeEditor.App` (add `-- --offline` to try it with the virtual unit only).

**Linux:** no release build yet; run it from source as above (.NET 10 SDK, `libasound.so.2` from alsa-lib).

## Releases

Commits on `master` follow [Conventional Commits](https://www.conventionalcommits.org/): `feat: …` for new features, `fix: …` for bug fixes (`chore:`, `docs:`, `refactor:`, `test:`, `ci:` don't make a release). [release-please](https://github.com/googleapis/release-please) keeps a release pull request with the next version and the changelog up to date; merging it creates the tag (`v0.2.0`), the GitHub release and `CHANGELOG.md`, and `.github/workflows/release.yml` builds the self-contained Windows and macOS apps and attaches the zips (`tools/macos/make-app.sh` wraps the macOS build into an `.app`). Before 1.0 a `feat` bumps the minor version and a `fix` the patch. `ci.yml` builds and tests every push and pull request.

## Running the app

```bash
dotnet run --project src/AxEdgeEditor.App
dotnet run --project src/AxEdgeEditor.App -- --offline   # virtual unit only, never touches the hardware
```

**Connection** is chosen in the top bar (the button showing the connection state → *Connection* menu):
- **USB** – AX-Edge connected with a cable.
- **Bluetooth** – turn on Bluetooth on the AX-Edge and click *Search again*. **Don't pair it manually in Windows**: the AX-Edge starts MIDI only on the connection on which it was paired, and after its own pairing Windows closes the idle connection within ~3 s ("MIDI Offline"). So when connecting, the editor removes the old pairing, connects, pairs **on that same connection** and subscribes to MIDI right away (its own BLE-MIDI over GATT, not the Windows MIDI driver). Ready in ~6 s; a whole program is read in ~1 s.
- **MIDI (macOS)** – on a Mac every connection is a CoreMIDI port, so the menu shows *MIDI* for both. USB works with a cable;
  for Bluetooth, turn on Bluetooth on the AX-Edge, connect it in *Audio MIDI Setup → Window → Show MIDI Studio → Bluetooth*
  and click *Search again* (the editor's own Bluetooth pairing above is Windows-only). Tested with firmware 1.01: connecting,
  reading the library and live edit work over Bluetooth.
- **MIDI (Linux)** – USB through the ALSA sequencer, so it shares the port with PipeWire and other MIDI programs. The
  menu lists every ALSA port that can both send and receive (e.g. *AX-Edge MIDI IN1*); no ports at all usually means no access
  to `/dev/snd/seq` (the `audio` group). Unplugging is noticed (sending fails at once with a clear message) and plugging the
  unit back in reconnects by itself, following ALSA's port announcements. Bluetooth isn't supported on Linux yet. Tested
  with firmware 1.01: connecting, reading the library, live edit, unplugging and plugging back in.
- **Virtual AX-Edge** – offline, on top of the newest backup in `backups/` (or `AXEDGE_BACKUP`, or the first argument). Writes go to memory only; backup files are never changed.

**Starting fast:** the library of the real unit is kept in `%LOCALAPPDATA%\AxEdgeEditor\library-cache.json` (macOS: `~/Library/Application Support/AxEdgeEditor/`), so the editor starts at once and then refreshes it from the unit in the background (status bar): first every program's name (~12 s over Bluetooth), then the user tones' names (~6 s), then which tones the parts and the vocoder carrier play and which parts are on (only those bytes, ~45 s) – about a minute for the whole unit. The requests are pipelined: up to 32 are sent without waiting for each reply, which the AX-Edge handles without losing any (anything missing is read again). A program you open is always read whole and fresh (~1 s); one that was read whole before is shown at once from the cache and becomes editable as soon as the unit confirms it is unchanged (if it changed there, the current version replaces it). With no cache yet, the newest backup (next to the app, in the repository's `backups/` or in `Documents\AX Edge Editor\Backups`) is used; with none, the list fills in as the refresh goes.

On startup a connected AX-Edge wins; the last choice (USB / Bluetooth / virtual) is remembered in `%APPDATA%\AxEdgeEditor\settings.json`, together with the UI language.

### Editing and saving

- Edits are made on a copy of the program. The top bar shows the number of unsaved changes – click it for the list of changed settings, *saved value → edit*, grouped like the tabs; **Revert** throws them away. Switching to another program, reconnecting or closing the window with unsaved edits asks first: **Save**, **Discard** or **Stay** (unwritten system settings: discard or stay). **↶ / ↷** (Ctrl+Z, Ctrl+Y) undo and redo step by step – one action is one step, dragging a slider counts once.
- **Live** sends every edit to the unit's Temporary Program, so you hear it immediately – nothing is stored, just like the mobile editor. Live edit stays on when you switch programs.
- **A/B** (next to *Live*, Ctrl+B / ⌘B): while live edit is on and there are unsaved edits, the unit plays and the editor shows the saved version of the program instead of the edits, and back. Only the bytes that differ are sent, so switching is instant; editing pauses while the saved version is shown. Save, Revert and switching Live off end the comparison.
- **Save** (and restoring or rearranging) first reads the slot and stores a safety copy in `%LOCALAPPDATA%\AxEdgeEditor\slot-backups`, then writes all blocks and reads them back to verify.
- Full backups made in the app go next to the newest existing backup (the repository's `backups/` when run from source), otherwise to `Documents\AX Edge Editor\Backups`.
- The status bar at the bottom shows what the editor is doing right now (connecting step by step, loading or saving a program block by block, backups), with a progress bar when the amount of work is known; *History* lists the last finished operations.
- **Updates:** at startup a released build asks GitHub for the newest release (nothing about you is sent). When a newer one is out, a window says so with *Download the new version* (opens its release page) and *Close*; the sidebar then keeps a "Version x.y.z is out" button that opens the same page. Local builds don't check.
- **Keyboard:** Ctrl+S saves (on the System screen it starts writing the settings), Ctrl+B switches A/B, PgUp / PgDn switch to the previous / next program, Ctrl+1…4 open Program, Library, Backups, System. On macOS it is ⌘ instead of Ctrl.
- **Playing shows the zones:** the notes you play on the unit light up on the keyboard in *Parts & zones*, and each part's key and velocity bar marks whether that part sounds (a dot) or not (a tick). Nothing is sent to the unit for this.
- **Whole keyboard:** the key zones cover C-1…G9 – everything the unit reaches with Octave ±3. When the window is too narrow for all of it, the keyboard scrolls sideways (trackpad, Shift+wheel, or dragging a bar to an edge) and a strip above the zones shows the whole range with a window you can drag; notes you play outside the view scroll into it.
- **Copy from…** (next to the program tabs) takes settings over from another program: a part's sound & mix, zones, EQ or MFX into any part, or the program's IFX, chorus, reverb, arpeggio, vocoder (with its carrier) or controller functions. The source is read fresh from the unit; the result is ordinary unsaved edits.
- Logs (every message sent to the unit, errors) are in `%LOCALAPPDATA%\AxEdgeEditor\logs\editor-yyyyMMdd.log`.

### Language

The language button in the sidebar switches between English and Czech. The default follows the system UI language (Czech for `cs`, otherwise English).

### Finished screens

- **Program → Parts & zones** – part cards, keyboard with key and velocity zones (drag with the mouse), part inspector
- **Program → Controllers** – controller functions, controller × part matrix
- **Program → Effects** – signal path part → MFX → DRY/IFX, editor for MFX 1–4, IFX, Chorus, Reverb
- **Program → EQ** – 3-band EQ of each part with a response curve
- **Program → Arpeggio** – on/off, hold, program tempo, motif, grid, octave range, note length, shuffle, velocity and which parts play it, with a piano-roll preview of the pattern for a C–E–G chord
- **Program → Vocoder** – on/off, character (envelope), level, carrier level, mic sensitivity, mic mix and high-pass, a signal-path overview, and the carrier – the program's fifth part – with its keyboard zone and EQ; while this tab is open the inspector edits the carrier (tone, tuning, playing)
- **System** – the instrument's own settings: master tune and transpose, scale tune on/off, tempo source and system tempo, velocity curve and offset, fixed or played velocity, mic noise suppressor; the system functions of the ribbon, mod bar, knob, pedal and the 7 buttons (latch / momentary), pedal polarity; MIDI channels, receive / transmit of program change and bank select, System Control 1–4; the 5-band Master EQ with a response curve, the 3-band Master Comp, and the system chorus and reverb. Changes are written with *Write to the unit…*: after a confirmation the current settings are saved to `%LOCALAPPDATA%\AxEdgeEditor\slot-backups\System <date>.syx`, then only the changed blocks are written and read back.
- **Library → Programs** – the unit's 320 slots next to a second library: a library on the PC (`.axlib` in `Documents\AX Edge Editor\Libraries`, e.g. a setlist or the whole unit saved at once, with the user tones the programs use) or a backup (read only). Programs are dragged between them and within the unit: between rows = insert (the slots below shift down to the nearest empty slot, or the last program drops out), onto a row = replace (from outside) or swap (within the unit), Ctrl = copy; Alt+↑/↓ moves the selected slot. Everything is a plan until *Write to the unit*: the confirmation lists every slot, warns when a user tone in the unit differs from the one the library expects, and each slot is read fresh, backed up, written only if it really changes and verified. PC libraries save their order straight to the file; import and export copy `.axlib` files.
- **Library → Tones** – user tones with category and "used in", filters for unused / duplicates / empty, and the programs (and parts) that use the selected tone
- **Backups** – full backup of the unit from the app (all programs, tones, system; roughly 11 min over Bluetooth), list of backups and of the per-slot safety copies, restoring any program from them into any slot. A new full backup also becomes the library.

Every screen of the instrument is now there; the scale tune itself (the per-note tuning) is still edited on the unit.

## Probe

By default everything outgoing goes through `ReadOnlyTransport`, which lets only Identity Request and RQ1 (data request) through.
Writes (DT1), Program Change or other messages cannot leave. The exceptions are `rename-program`, which writes just the 16-byte name, and `preset-tones`, which only touches the Temporary Program (see below).

```bash
dotnet run --project tools/AxEdgeEditor.Probe -- ports
dotnet run --project tools/AxEdgeEditor.Probe -- devices
dotnet run --project tools/AxEdgeEditor.Probe -- identity
dotnet run --project tools/AxEdgeEditor.Probe -- current
dotnet run --project tools/AxEdgeEditor.Probe -- programs 1 10
dotnet run --project tools/AxEdgeEditor.Probe -- tones 1 10
dotnet run --project tools/AxEdgeEditor.Probe -- read "10 00 00 00" 37
dotnet run --project tools/AxEdgeEditor.Probe -- dump
dotnet run --project tools/AxEdgeEditor.Probe -- check 1 1
dotnet run --project tools/AxEdgeEditor.Probe -- backup --dir backups
dotnet run --project tools/AxEdgeEditor.Probe -- rename-program 72 "My Bass" --dry-run
dotnet run --project tools/AxEdgeEditor.Probe -- preset-tones --file docs/preset-tones.json
```

`watch` keeps reading the edit buffer and the system area and prints every byte that changes, decoded with the editor's model – change something on the unit's panel and see where it lands (read-only).

`speed` compares ways of reading (one request at a time, pipelined, partial and multi-block requests) and `library` times the app's first-load reads and spot-checks them against whole-block reads – both read-only.

`--device <name>` / `--bt` chooses what to talk through. Bluetooth diagnostics: `scan`, `gatt`, `pair`, `unpair`, `pairconnect`, `ble`, `sniff`.

`backup` saves into `backups/AX-Edge <date>/`:
- `system.syx` – system settings
- `programs/P001 <name>.syx` – all 26 blocks of a program (Common, Tone 1–5, EQ, MFX 1–5, Zones, IFX, Chorus, Reverb, Arpeggio, Vocoder)
- `tones/T0001 <name>.syx` – all 33 blocks of a tone (Common, MFX, PMT, 4× Partial, envelopes, LFO, EQ, Synth)
- `manifest.json` – names, categories, which tones each program uses, errors

Each block is one DT1 message with its own address, so any other SysEx tool can read the `.syx` files.

## Deviations from the MIDI Implementation PDF (verified on the unit)

- The model ID is `00 00 00 52` (the PDF once says `00 00 77`).
- Program MFX (04) is at `00 36 00`, not `00 37 00`.
- Partial Pitch Env has size `2D` and Filter Env `2C` (the PDF text has them swapped).
- Identity Reply returns device ID `7F`; the actual device ID is `10`.

## Preset tones

The SysEx address map has no area for the 1296 preset tones, so their names can't be read directly. `preset-tones` puts each preset into part 1 of the Temporary Program, reads the name and category from the Temporary Tone, and restores part 1 at the end – nothing is stored in the unit. Over Bluetooth it takes about 7 minutes. The result is `docs/preset-tones.json` (`[{"n":1,"name":"AX Classic Lead","cat":34}, …]`), which is built into the app; the part's tone picker then offers the presets grouped by category.

## Effects catalog

The MIDI Implementation doesn't contain the names of effect types or their parameters. They are in `docs/effects.json`, extracted from the Roland AX-Edge Parameter Guide (`AX-Edge_ParameterGuide_eng03_W.pdf`, MFX/IFX pp. 40–77, Chorus pp. 32–33, Reverb pp. 34–35); it is built into the app. A file named `effects.json` or `preset-tones.json` next to the exe replaces the built-in one (when run from source, the ones in `docs/` are used, so edits show without a rebuild). For 1091 of 1195 parameters it also contains the value format (lists, notes 1/64T…2/1, dB, %, Hz, pan, balance); 326 of them are verified against real data from the unit. It is generated by the scripts in `tools/catalog/` (pdfplumber):

```bash
python tools/catalog/extract_values.py docs/AX-Edge_ParameterGuide_eng03_W.pdf 41 77 "^(\d\d) (.+)$" <scratch>/mfx_vals.json
python tools/catalog/build_catalog.py <scratch> "backups/<backup>" docs/effects.json
```

Format (simplified):

```json
{ "mfx": { "1": { "name": "Equalizer", "parameters": ["Low Freq", "Low Gain"] } },
  "chorus": { "1": { "name": "Chorus" } }, "reverb": { "1": { "name": "Room" } } }
```

## Screenshots and tests

Screenshots without opening a window (headless, virtual unit, both languages):

```bash
dotnet run --project tools/AxEdgeEditor.Screenshots -- screenshots
```

```bash
dotnet test
```

## License

[MIT](LICENSE) © 2026 Kryštof Andráš

This is an unofficial project, not affiliated with or endorsed by Roland Corporation. Roland and AX-Edge are trademarks
of Roland Corporation. The bundled third-party libraries (Avalonia, CommunityToolkit.Mvvm, DryWetMIDI, the Inter font)
keep their own licenses.
