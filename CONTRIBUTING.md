# Contributing

## Adding a translation

The texts of Direct Party Sync are in `lang/<tag>.json`: one flat JSON object per language, key to text. `lang/ja.json`
is the language the source was written in and holds every key; `lang/en.json` is the English translation. The game
language is read from Godot's `TranslationServer`, and the first of these that has the key is shown: the game's language
(`pt-BR`, then `pt`), Japanese (the base language), English, and as a last resort the key itself. A missing key never
breaks anything; it shows in another language.

To add a language:

1. Copy `lang/en.json` to `lang/<tag>.json`. The tag is the language code of the game's locale, such as `fr`, `de`,
   `ko`, `zh-CN` or `pt-BR` (letters and digits, groups of up to 8 joined by `-`).
2. Translate the **values only**. Keep every key as it is. Keep the placeholders `{0}`, `{1}`... (and their formats
   such as `{0:N1}`) in the text: they are filled in with names, numbers and sizes, and may move in the sentence but
   must not be dropped or renamed. `{{` and `}}` are literal braces. `\n` is a line break.
3. Keep the text short. Buttons and columns have limited room (see "Screens to check" below).
4. Run the checks (they need the .NET 9 SDK and no game):

   ```powershell
   dotnet run -c Release --project tests/I18nTests
   ```

   They check that every key used in the source exists, that your file has the same keys as `ja.json`, that each
   key has the same placeholders, and that no text is empty.
5. Open a pull request with the new file. Say who translated it and which game version you looked at.

The language is found from the file: there is no list of languages in the code. Every file in `lang/` is embedded in
the DLL at build time; no other change is needed.

### Trying a translation without building

Put the file in `DirectPartySyncData\lang\<tag>.json` in the game folder (next to `DirectPartySyncData\update-source.json`)
and restart the game. A file there adds a language, or adds to / overrides keys of an existing one. A file is ignored
as a whole when it is not valid JSON, is not a flat object of non-empty texts, is larger than 512 KB, has more than
5000 entries or a text longer than 4000 characters, or when its name is not a language tag. At most 64 files are read.

### Adding or changing a text in the code

- Screens and the other edges call `T("area.name", args...)`. Domain code and the wire protocol never translate: they
  return a `Msg` (a key and arguments) or throw `Coded.Data(new Msg(...))`, and the screen or the application layer
  turns it into text with `Loc.Of(msg)` / `Loc.Describe(error)`.
- Add the key to **both** `lang/ja.json` and `lang/en.json`, with the same placeholders. Use `area.name` keys in
  lower camel case. Do not build keys by joining strings: the tests find keys by reading the literals in the source.
- Log lines (`GD.Print`, `GD.PushWarning`) and messages thrown to plugin authors are not translated.

## Screens to check in the game

English is usually longer than Japanese for sentences and shorter for labels, and some controls have a fixed size.
When changing texts or layout, look at these in both `ja` and `en` and fix cut-off text, wrapped buttons
or overlapping rows (columns with a fixed width cut the text with `…`; the full text is in the tooltip):

| Screen | What to look at |
| --- | --- |
| Mod list screen (`Mods`) | the three buttons added under the mod name: "Sync and sharing", "Mod diagnostics", "Trusted Steam hosts" |
| Multiplayer menu | the "Return to the synced lobby" button (420 px minimum) |
| Share screen (hosting) | category list; row columns (state 110 px, size 110 px, source 120 px); the summary column on the right (30 pt heading "Dependencies OK"); profile box and its 90 px Save button; footer buttons ("Select all cosmetics", "Reset to recommended", "Create without sharing", "Create with this selection") on one row; the saved profiles popup (row text, "Set as default", "Load", "Delete") |
| Join screen | group list on the left (e.g. "Already have 3"); row columns (state 110 px, kind 130 px, size 120 px); the summary column; "Sync and join" / "Restart and join" (380 px) next to the auto-restart check box in the footer; the details popup |
| Download progress (in the join screen) | the three numbers row, per-mod rows (state column 90 px, amount 200 px, speed 130 px) |
| Rejoin screen | five step lines (28 pt), the three footer buttons |
| Sync panel (old window, opened from the mod screen) | the category tree (second column 210 px), the buttons rows (800 px wide), the status line, profile row |
| Appearance screen | footer buttons ("Back (discard changes)", "Reset to game default", "Save and close"), the 430 px summary cards |
| Dialogs | the confirmation dialogs wrap by themselves; check the long ones (safe mode, party exit, required settings, unclassified mods), and the diagnostics window with its two buttons (280 px) and the trusted hosts window (680 px wide, row text wraps) |

## Tests

All tests run without the game, with `STS2_PATH` pointing at the game folder for the projects that build against it:

```powershell
$env:STS2_PATH = "<game folder>"
powershell -File tools\package.ps1
dotnet run -c Release --project tests/UnitTests
dotnet run -c Release --project tests/I18nTests
dotnet run -c Release --project tests/Wire
dotnet run -c Release --project tests/Smoke
dotnet run -c Release --project tests/Formats -- src/DirectPartySync.Mod/bin/Release/net9.0/DirectPartySync.dll
dotnet run -c Release --project tests/Recovery -- dist/dps-restore/dps-restore.dll
```

`tests/Formats` compares the strings and shapes the DLL writes or sends with `tests/Formats/baseline.txt`. A change of
a text in `lang/*.json` does not touch it (the texts are not in the code); a new key does, because the key is a
literal. Look at the difference, and regenerate with `--write` only when it is what you meant.
