---
name: textra
description: Write, review and check the manuals of a Textra project (a folder with project.yml) through the textra MCP server ("textra mcp").
---

# Textra

The plugin starts the server with `textra mcp` in the folder the assistant works in: open the assistant in the
project folder (the one with `project.yml`) or a folder inside it. `textra` is installed with Textra,
which puts it on the PATH; if the server does not start, open a new terminal or restart the assistant after installing.

## Workflow

1. `list_manuals` and `list_topics` to locate the change.
2. `read_topic` before writing. `write_topic` replaces the whole file: keep the YAML header and everything you don't
   mean to change. `new_topic` creates a topic under a parent (empty parent: a chapter).
3. Review the problems `write_topic` returns; run `check` before finishing. `build` generates the HTML help and the
   PDF.

## Topic format

- Topics live in `manuals/<manual>/docs/`; shared content in `shared/`, included with `--8<-- "file.md"`.
- YAML header: `id`, `status` (`draft`, `review`, `approved`), `owner`, `keywords`, `hidden`, `conditions` (the topic
  and its subtopics only in manuals where one is active). A topic with only `include: <chapter>` stands for the shared
  chapter `shared/<chapter>/`; images any manual uses go in `shared/images/`.
- Images go in `docs/images/`. An image alone in its paragraph with alt text is a numbered figure; a link to it is a
  reference ("Figura N" or "Figure N", in the manual's `language`). Width: `![Caption](../images/a.png "width=60%")`.
- Callouts: `> [!NOTE]`, `> [!TIP]`, `> [!IMPORTANT]`, `> [!WARNING]`, `> [!CAUTION]`; `> [!INTERNAL]` is never
  published. A title may follow the marker (`> [!TIP] Shortcut`); `-` or `+` after it makes the callout fold in the
  help, closed or open: `> [!DETAILS]- More information` is a plain section that folds. The PDF prints them open.
- Conditional text: `<!-- if: a, b -->` … `<!-- end if -->`, `<!-- if not: a -->`, `<!-- else -->`; around blocks or
  inside a paragraph. A condition can test a variable: `<!-- if: plataforma = pda | web -->`. Variables: `{{name}}`;
  `project.yml` declares them (type `text`, `choice`, `number`, `version` or `date`, options, default) and each
  `manual.yml` gives its values.
- Anchors: `# Title {#id}` or `<a id="name"></a>`; link with `topic.md#id`. Merged table cells: `<` (joins left), `^`
  (joins above).

## Privacy

Keep project content local unless the user explicitly authorizes sharing it.
