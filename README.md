# VNTextMiner

Read Japanese visual novels with a dictionary on the game screen. Click a word in the dialogue to see its reading, meanings, conjugation, and JLPT level. Save vocabulary to Anki with the original sentence and a screenshot from the scene.

[Download VNTextMiner for Windows](https://github.com/GooseLander07/VNTextMiner/releases/latest)

## Install

1. In the latest release, download **VNTextMiner-win-x64.zip** from **Assets**.
2. Extract the entire ZIP to a folder you can write to, then open **OverlayApp.exe** from that folder.
3. On first launch, choose your in-game shortcuts and give VNTextMiner time to build its local dictionary index.

The Windows x64 bundle includes the .NET runtime, Japanese OCR models, and Jitendex. OCR and dictionary lookups run offline. Anki is optional.

To upgrade, close VNTextMiner and extract the new release to a fresh folder. Your settings, saved game profiles, and OCR history are stored separately in `%LOCALAPPDATA%\VNTextMiner`.

## Set up a game

1. Run the game in **windowed** or **borderless windowed** mode.
2. Open **Settings → Game and shortcuts** and select the game under **Game window**. Use **Refresh** if you opened the game after VNTextMiner.
3. Select **Redraw dialogue area** and drag a box around the text. Leave a little space below the lowest line for underlines.
4. Hover over a word and click it. Scroll through the popup for alternate readings and meanings. Click outside the popup or use **×** to close it.

With VNTextMiner running, returning to a saved game restores its dialogue area and freeze preference. The app uses the area you selected for that game.

### Shortcuts

| Default shortcut | Action |
| --- | --- |
| **Ctrl+Alt+F8** | Toggle in-game lookup. Turning it off returns you to VNTextMiner and pauses automatic activation. |
| **Ctrl+Alt+F9** | Redraw the dialogue area. |
| **Ctrl+Alt+F10** | Freeze the current OCR results or resume scanning. |

Change shortcuts in **Settings → Game and shortcuts**. For animated dialogue boxes, enable **Freeze after finding dialogue**. VNTextMiner holds the words in place once the reading stabilizes. Advance the game and use the freeze shortcut to capture the next line.

## Dictionary and history

- **Look up inflected words.** The popup shows the dictionary form and recognized conjugation. Entries with the same spelling and reading share a heading, with distinct meanings underneath.
- **See JLPT level at a glance.** Underlines can appear on hover or stay visible. N5 is blue, N4 green, N3 yellow, N2 orange, N1 red, and unlisted words grey. Levels come from vocabulary study lists.
- **Revisit a scene.** Use **Dialogue history** to filter captures, look up their words, or copy a line. OCR history and game screenshots are stored locally. **Pause clipboard** controls whether copied text appears in the app.
- **Search directly.** Use **Dictionary search** to look up a word from any source. The dictionary settings control theme, width, definition text size, examples, and source dialogue.

## Mine vocabulary with Anki

1. Install [Anki](https://apps.ankiweb.net/). In Anki, open **Tools → Add-ons → Get Add-ons** and enter `2055492159` for [AnkiConnect](https://ankiweb.net/shared/info/2055492159). Restart Anki and leave it open.
2. In VNTextMiner, open **Settings → Anki**, select **Refresh Anki**, and choose your deck.
3. Look up a word in a game capture and select **Preview Anki card**. Review the reading, meaning, and source sentence, then save the card.

VNTextMiner creates its **VNTextMiner Vocabulary** note type when you first save with it. The front shows the headword. The back includes the reading, a short definition, the highlighted game sentence, and the screenshot. You can choose another note type per deck and map its fields in Settings. Existing cards are marked **In Anki** when AnkiConnect can match them.

## Troubleshooting

| Issue | What to check |
| --- | --- |
| The overlay is missing or offset | Confirm the selected game is in the foreground and in windowed or borderless mode. Redraw the region after changing the game’s layout or UI scale. |
| Text is misread or split | Tighten the region around the dialogue and exclude animated icons where possible. Extremely stylized text can still cause OCR errors. |
| A shortcut does nothing | Check **Change shortcuts** for conflicts. The overlay toggle also pauses automatic activation until you turn it back on. |
| Bundled OCR cannot start | Re-extract the full bundle. Windows Japanese OCR is available as a fallback when its language pack is installed. [Windows OCR setup](https://learn.microsoft.com/windows/powertoys/text-extractor#supported-languages) |
| Anki status is unavailable | Open Anki, confirm AnkiConnect is enabled, then select **Retry** in the popup or **Refresh Anki** in Settings. |

## Build from source

Use the .NET 10 SDK on Windows. Build the solution with `dotnet build VNTextMiner.sln -c Release`. For source builds, add the original Yomitan-format Jitendex archive as `jitendex.zip` next to the executable. Optional data includes MeCab IPADIC in `dic/ipadic`, a JLPT pack as `jlpt.zip`, and Yomitan metadata packs in `dictionaries/`.

To create the self-contained release ZIP, run `./publish-portable.ps1 -DataDirectory <dictionary-folder>` with the appropriate Visual Studio x64 redistributable files available. The data directory must contain `jitendex.zip`. The script also packages `jlpt.zip` and licensed IPADIC data when supplied.

## License and credits

VNTextMiner is distributed under the [MIT License](LICENSE).

- **Jitendex** by Stephen Kraus is distributed under CC BY-SA 4.0. Its archive includes attribution for JMdict, Tatoeba, and other upstream material. [Jitendex licensing](https://jitendex.org/pages/legal.html)
- **PaddleOCR** model weights and recognition character data are distributed under Apache 2.0. [Model sources and checksums](OverlayApp/OcrModels/NOTICE.md)
- **MeCab IPADIC** includes its copyright and redistribution terms in the bundled `COPYING` and `AUTHORS` files. [MeCab](https://taku910.github.io/mecab/)
- **JLPT vocabulary data** comes from Stephen Kraus’s conversion of Jonathan Waller’s vocabulary lists. [Yomitan JLPT vocabulary pack](https://github.com/stephenmk/yomitan-jlpt-vocab)
