# Animated presentations

Presentations live in their own dockable panel. Open **View > Presentation**, or ask an agent to explain the codebase. The agent uses only two tools; it does not need coordinates, a scripting language, or rendering APIs. Each slide is compiled and validated before it becomes visible.

## Authoring

Call `presentation_new`:

```json
{"title":"How a request moves through the IDE","theme":"midnight"}
```

Then call `presentation_add_slide` once per slide, in order:

```json
{"title":"From intent to result","text":"Follow the request from the panel into the harness.","layout":"title"}
```

```json
{
  "title":"Three responsibilities",
  "layout":"flow",
  "duration":12,
  "blocks":[
    {"title":"Panel","text":"Collects the user's request","detail":"The panel owns the conversation UI and displays streamed results."},
    {"title":"Harness","text":"Chooses and runs tools","detail":"The harness coordinates the model and executes validated tool calls."},
    {"title":"Workspace","text":"Supplies code and context","targetSlide":3}
  ]
}
```

```json
{"title":"The presentation entry point","file":"Services/Ai/Tools/PresentationNewTool.cs","searchString":"ExecuteAsync"}
```

```json
{
  "title":"Before and after",
  "layout":"compare",
  "blocks":[
    {"title":"Before","text":"Each slide navigated the editor and displayed an overlay."},
    {"title":"Now","text":"A dedicated stage captures content and plays the explanation.","animation":"zoom"}
  ]
}
```

```json
{
  "title":"A visual building block",
  "layout":"media",
  "blocks":[{
    "kind":"svg",
    "title":"Panel → Harness",
    "text":"<svg xmlns='http://www.w3.org/2000/svg' width='800' height='300' viewBox='0 0 800 300'><rect x='30' y='80' width='280' height='140' rx='24' fill='#9caeff'/><path d='M340 150H450M430 130L450 150L430 170' stroke='#9caeff' stroke-width='8' fill='none'/><rect x='490' y='80' width='280' height='140' rx='24' fill='#54dec3'/></svg>",
    "detail":"The UI passes a request to the harness."
  }]
}
```

Layouts infer sensible defaults when omitted: no blocks gives a title slide; one code/image/SVG block gives code/media; otherwise cards.

| Layout | Content |
| --- | --- |
| `title` | Headline and optional subtitle; no blocks |
| `cards` | 1–6 blocks in a balanced grid |
| `flow` | 2–4 connected steps |
| `compare` | Exactly two blocks side by side |
| `code` | One code block, with line numbers and a highlighted search match |
| `media` | One image or SVG block, fitted without cropping |

Blocks accept `kind` (`text`, `code`, `image`, `svg`, `metric`), `title`, `text`, optional `detail`, and optional `targetSlide` (1-based). Metrics show `text` as a large value. Images use `file` inside the loaded project. SVG uses inline `text`. Provide an informative title/detail as the text alternative for visuals.

For code blocks, supply inline `text`, or `file` with optional `searchString`, `startLine` and `lineCount` (default 12, maximum 18). Search uses the first case-insensitive match and reports an error when absent. File content is captured when added. The old top-level `file`/`searchString`/`text` call shape remains accepted for existing conversations.

Use short headlines and 1–3 blocks for the clearest slides. Long on-stage text is wrapped and ellipsized; **Details** preserves the complete content for reading and copying. Put longer explanations in `detail`.

## Motion and interaction

Entrances are staggered automatically. Each block can override `animation` (`rise`, `fade`, `zoom`, `typewriter`, `none`) and `delay` in seconds. Slide `duration` defaults to 10 seconds and accepts 3–120 seconds. All entrances must finish within the duration. This is a declarative scene format; SVG scripts and embedded SVG animations are unsupported.

The first slide animates into view and waits. **Play** advances through the slides currently available, stopping at the end. **Replay** restarts the current slide. **Back**, **Next**, the slide chooser, and the seek bar let the user explore freely. Space toggles playback and Left/Right navigate when the stage has focus. Reduced motion displays content immediately while retaining playback timing.

Click a card to pause and inspect its text/detail. A card with `targetSlide` jumps to that slide; destinations not yet added show a helpful message. **Details** offers the same branch and source actions through native keyboard-accessible controls. Only **Open source** changes the editor selection. Hiding the panel suspends playback and releasing it detaches rendering hooks; reopening resumes from the same time.

Themes are `midnight`, `paper`, and `ocean`. The Skia stage uses a fixed 16:9 composition fitted to the available panel area, with CPU raster rendering and no required GPU context. Images and SVGs are prepared once; decoded assets are released when slides change or the panel unloads. **Export PNG** saves the current frame at 1920×1080. Video encoding, audio tracks, arbitrary scripts and persisted deck files are not part of this version.

## Limits

- 100 slides, 6 blocks per slide, and 64 MB of encoded image assets per deck.
- Titles: 120 characters per slide, 80 per block. Subtitle: 600. Block text/code: 2000. Detail: 4000. Metric value: 24.
- Source files: 2 MB. Images: 8 MB compressed, 16 million pixels, normalized to fit 1280×720.
- SVG: 100000 characters, 1000 static elements, nesting depth 32. Shapes, text, gradients and clipping are supported. Scripts, external resources, DTDs, CSS/style elements and embedded images are rejected. Use direct fill/stroke attributes.
- Source and image paths must stay inside the project; symlinks and junctions are rejected.

Starting a new deck replaces the previous in-memory deck. Late tool completions from an older deck are rejected rather than appended to the new one. Adding slides to the current deck does not restart its animation or steal focus.
