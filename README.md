# pdf2docx&md

**English** · [Tiếng Việt](README.vi.md)

A Windows desktop app (WPF front end + Python backend) that converts PDF files into editable Word documents (.docx or .doc),
and splits books into one Markdown file per chapter so they can be translated with an AI assistant and merged back
into Word.

## Features

- **Three conversion engines**
  | Engine | Result | Best for |
  |---|---|---|
  | *pdf2docx* | Each PDF page becomes a fixed frame in Word; closest to the original layout | A Word file that looks exactly like the PDF |
  | *Reflow (for translation)* | Continuous text: real paragraphs, sentences split across pages are rejoined, chapter titles become Word headings (usable in the Navigation Pane), images keep their original JPEG data; large images (covers, color plates, full-page illustrations) get a page of their own sized to the image (portrait/landscape), filling the page | Translating, editing, or feeding text to AI; single-column books such as novels |
  | *Microsoft Word* | Uses Word's built-in PDF import (no progress report, always converts the whole file) | When the other two engines give odd results |
- **Cleanup**: finds lines repeated at the top or bottom of many pages (page numbers, watermarks, running book titles)
  and removes them. Works with every engine.
- **Font mapping**: fonts embedded in the PDF but missing on Windows (e.g. *Liberation Serif* from calibre) are replaced
  with a Windows font of the same character width, so Word does not substitute a wider font and overflow the page.
- **Smaller files**: PNG images produced by pdf2docx are recompressed to JPEG.
- **Responsive UI**: conversion runs in a separate process with live progress, page-range selection, and a Cancel
  button that stops immediately, deletes the partial file, and closes any background Word instance the app opened.
- **PDF preview**: shows page 1, page count, file size, and warns when no text layer is found (likely a scanned PDF).
- **Bilingual interface** (English / Vietnamese) and light/dark theme, switchable on the Settings page. Language, last folders, engine, and options are
  remembered in `settings.json`.

## Requirements

- Windows, Python 3.9+
- Microsoft Word is required only for the *Microsoft Word* engine and for `.doc` output.

```
py -m pip install -r requirements.txt
```

Dependencies: `pdf2docx`, `pymupdf`, `pywin32`.

## Run

**Double-click `PdfToWord.exe`** (next to `backend.py`). For a desktop icon: right-click `PdfToWord.exe` →
*Show more options* → *Send to* → *Desktop (create shortcut)*.

`PdfToWord.exe` must stay in the tool folder (or a subfolder) so it can find `backend.py`. It runs Python with `py`;
to use another Python, enter the path to `python.exe` under **Settings → Python command**. Missing libraries are
reported with the `pip install` command to run. Requires the .NET 10 Desktop Runtime.

After changing the interface code, rebuild the exe by double-clicking `build-exe.cmd` (requires the .NET 10 SDK).

## Usage

1. **PDF file**: click *Choose...* or paste a path and press Enter (surrounding quotes are removed automatically).
2. **Format**: DOCX or DOC (Word 97–2003). The output file extension follows the format.
3. **Engine**: pick one from the table above.
4. **Options**
   - **Remove repeated page numbers/watermarks** (on by default).
   - **Keep PDF layout** (pdf2docx only, on by default): uses *Exactly* line spacing taken from the PDF so the last line
     of a page does not spill onto a new page. Turn it off if you plan to change font sizes a lot in Word.
5. **Pages**: *All* or a custom range (from/to). The Microsoft Word engine always converts the whole file.
6. **Save to / File name**: defaults to the PDF's folder and name. The app asks before overwriting.
7. **Convert**, then **Open folder** to see the result. **Cancel** stops right away.

## Translation workflow (one .md file per chapter)

The **Translate** page has three main buttons (*Auto-translate…* is described below) and a per-chapter progress table:

1. **Export .md per chapter**: reads the PDF like the *Reflow* engine and creates a folder `<PDF name> - ban dich/`:

   ```
   01 - Table of Contents.md, 02 - Chapter 1 ....md, ...   one file per chapter, upload to the AI to translate
   _so-tay-dich.md      translation glossary/style guide (paste once into your AI project instructions)
   _huong-dan.txt       step-by-step instructions
   da-dich/             save the translated files here (any file name)
   anh-goc/             original images, numbered: 03.jpeg ↔ the [[ẢNH 03]] line in the .md file
   anh-thay-the/        replacement images (e.g. localized color illustrations)
   _du-lieu/            formatting data used for merging (do not edit)
   ```

   Every paragraph to translate starts with an ID such as `[#0001]`. Merging is done by ID, not by file name, so a
   long chapter that the AI returns in several parts can simply be saved as several files in `da-dich/`.
   Exporting the same PDF again regenerates the source files but keeps `da-dich/` and an edited glossary.

2. **Import translation…**: choose that folder. The tool reads every file in `da-dich/` (newer files win) and checks
   for untranslated chapters, missing paragraphs, unusual length changes, possibly shortened paragraphs, paragraphs
   still in English, and banned words from the glossary. It then creates:
   - `<name> - tieng Viet.docx` (or .doc): untranslated paragraphs are kept in the original and **highlighted in yellow**;
   - `_bao-cao-kiem-tra.md`: a per-chapter list of issues with paragraph IDs.

**Replacing images**: save the new image in `anh-thay-the/` with a name that **starts with the image number**
(`03.png`, `03 - localized.jpg`), as JPG or PNG, then run *Import translation…* again. The new image takes the old one's
place and width while keeping its own aspect ratio, and is scaled down if it is wider than the page. Wrong, broken,
or unnumbered images are reported.

The default glossary is `so-tay-dich.md` next to `backend.py`; edit it on the **Glossary** page to apply to future exports.

### Auto-translate (Claude Code CLI)

Instead of uploading chapters to claude.ai one by one: click **Auto-translate…**, choose the exported folder, and pick
a model (*opus* is better, *sonnet* is faster and uses less quota). Requires Claude Code installed and logged in once
(`claude` → `/login`). It uses your **claude.ai plan quota**; no API key is needed.

- Only paragraphs **not yet** in `da-dich/` are translated, about 2000 words per call, and each result is saved right
  away as `da-dich/auto-<chapter>-<id>.md`. You can **Cancel** at any time; running it again continues where it stopped.
- The system prompt is the folder's `_so-tay-dich.md` plus rules for automatic mode. Each call includes the 15
  previously translated paragraphs as context to keep forms of address consistent.
- Paragraphs Claude skips are re-sent (up to 2 rounds). When the usage limit is hit, the tool waits until it resets
  and continues.
- When done, the tool runs *Import translation* automatically to build the Word file and the check report.
- To retranslate a paragraph: delete its line from the file in `da-dich/` (or delete the whole `auto-…` file) and run again.

## Interface pages

Windows 11 style interface (left navigation, light/dark); source in `wpf/`. UI strings come from `i18n.py`.

- **Library**: your series. Each series is a folder with `_bo-truyen.json` and its own glossary
  `_so-tay-bo-truyen.md`; every exported volume inside it (up to 3 levels deep) is picked up with its progress.
  *Add series…* also accepts an existing folder (e.g. where your volumes already are). A new series can start from the
  template (`so-tay-mau.md`), the tool default glossary, or a copy of another series. While a series is *in use*,
  *Export .md* puts new volumes inside its folder. Each volume's `_so-tay-dich.md` is only a copy of the series
  glossary: the tool overwrites it on every export, auto-translate, and import (an older, hand-edited copy is kept once
  as `_so-tay-dich.ban-cu.md`).
- **Convert**: drop a PDF onto the window, pick engine, format, pages, and output.
- **Translate**: per-chapter progress table (translated paragraphs, check warnings), export .md, auto-translate,
  import. Double-click a chapter to open its .md file.
  - **Step 0 – Choose pages**: *Export .md per chapter* opens a grid of page thumbnails; click pages (Shift for a range)
    or type `1-4, 150` to drop them. Dropped pages are left out of the .md files and the Word file. Choose them
    **before translating**: changing the list later renumbers paragraph IDs.
  - **Skip chapters**: tick the *Skip* column — the chapter is not translated (auto-translate included), not checked,
    and left out of the Word file. Stored in the folder's `_bo-qua.txt`; safe with existing translations.
- **Editor**: review chapter by chapter, one row per paragraph *original ↔ translation*; edit in place, tick
  *Reviewed*, filter to paragraphs with warnings / not reviewed, search. *Retranslate…* sends just that paragraph to
  Claude with your note (e.g. "more natural"); the result appears in the box for you to check before saving. Manual
  edits are stored in `da-dich/_sua-tay.md` and **always win** over other translations (auto-translate or files Claude
  returns later); reviewed paragraphs are stored in `_da-soat.json`. Double-click a chapter on the Translate page to
  open it here.
- **Terms**: checks the open volume against its glossary.
  - *Not in the glossary*: capitalized names/terms in the English text the glossary doesn't mention yet (fill them in
    **before translating**). Names already kept as is in the translation are hidden by default. *Add…* writes a row
    into the glossary's Terms table (the series glossary if the volume belongs to one); *Ignore* stores the word in
    `_thuat-ngu-bo-qua.txt`.
  - *Terms translated differently*: paragraphs containing a glossary term whose translation doesn't use the agreed
    rendering; *View* opens that chapter in the Editor, filtered by the term.
  - Terms table: `| A · B | X · Y |` pairs by position; `A, A2` in the English column = spellings of the same term
    (include the **spelling used by the English edition**, e.g. `Byt, Beat` → `Beat`); quoted text in the Vietnamese
    column (`"ma pháp" cũng chấp nhận`) = an also-accepted rendering.
- **Glossary**: edit the default glossary or the translation folder's glossary (Ctrl+S to save).
- **Images**: drop a new image onto the original; it is copied into `anh-thay-the/` with the right number
  (an older replacement goes to the Recycle Bin).
  - File names in `anh-thay-the/` must **start with the number** (`03.png`, `03 - localized.jpg`) or look like
    `anh 3`, `img_003`; other names (e.g. `FzjcILbWcAocV4G.jpg` saved from Twitter/X) go to **Unassigned images**
    instead of having a number guessed.
  - Unassigned images are **compared by content** with the originals (image fingerprints, robust to resizing,
    format changes and localized text) to suggest "Looks like image 12 (92%)". *Assign* (or *Assign all as
    suggested*) renames the file to `12 - <old name>`; if a suggestion is wrong, drag the image onto the right card.
  - Assigned images that look nothing like the original are flagged *Possibly wrong*; originals deleted from
    `anh-goc/` are flagged *Original image file missing* (on import that image is left out of the Word file —
    export again to recreate `anh-goc/`).
- **Settings**: language, light/dark, default model, Python command, environment check.

To edit the interface, open `wpf/PdfToWord.sln` in Visual Studio and press F5. Layout lives in `wpf/PdfToWord/Views/*.xaml`
(editable in the Visual Studio designer), logic in `ViewModels/`. Then run `build-exe.cmd`.

## PDF content languages

English, Vietnamese, Japanese, Chinese, and other Unicode text all convert; the interface language does not affect
the content. Notes:

- Scanned PDFs (images only) produce Word files containing images, not editable text (no OCR).
- Some PDFs use custom-encoded fonts that may produce garbled text in one engine; try another engine.
- Vertical Japanese text (tategaki) usually does not keep its vertical layout.

## Known limitations

- *pdf2docx*: Word re-wraps lines, so output can differ slightly from the PDF; a completely full page may spill one
  line onto a new page. Each page is its own frame, so a sentence split across pages stays in two paragraphs; use
  the *Reflow* engine to join them.
- *Reflow*: rebuilds text structure rather than page layout, so vector drawings (decorative lines) are dropped; not
  suitable for tables or multi-column pages. If the original PDF itself breaks a paragraph mid-sentence, the tool
  keeps it as is rather than guessing, to avoid wrongly joining poems or one-line-per-paragraph text.

## Project structure

```
PdfToWord.exe     the app (double-click to open) — built from wpf/ by build-exe.cmd
converter.py      conversion orchestration; runs in a separate process and reports progress through a Queue
reflow.py         "Reflow" engine: parses the PDF into a book model and writes it to Word
translate.py      exports one .md per chapter for translation, imports and checks translations
editor.py         Editor page: chapter original ↔ translation, manual edits, retranslate one paragraph
imagematch.py     matches replacement images to originals by image content
terms.py          term check: new terms not in the glossary, terms translated differently
series.py         series library: finds a volume's series, series glossary, volume list
so-tay-mau.md     glossary template for new series
autotranslate.py  translates missing paragraphs automatically with `claude -p` (Claude Code CLI)
so-tay-dich.md    default translation glossary (forms of address, terms, style, banned words)
pdfclean.py       detects and removes repeated page numbers/watermarks
backend.py        bridge for the WPF interface: runs jobs and returns JSON
wpf/              WPF interface (C#, .NET 10)
fonts.py          maps PDF fonts to equivalent Windows fonts
i18n.py           UI strings (add a language = add one key to STRINGS)
requirements.txt
```

Run the converter without the GUI:

```
py converter.py input.pdf output.docx [--engine reflow|word] [--start 5 --end 10] [--flow] [--keep-running] [--cancel-after 3]
```
