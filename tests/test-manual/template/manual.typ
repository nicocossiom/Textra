// Generic PDF template: cover, status sheet, contents, header and footer.
// The data comes from "document" in manual.yml; the words the template adds (labels) and the language (lang) come in
// the manual's language. It can be changed freely.

#let accent = rgb("#df0024")
#let grey = rgb("#808080")
#let blue = rgb("#448aff")

#let alert(kind: "note", title: none, body) = {
  let color = (note: blue, tip: rgb("#00bfa5"), important: rgb("#7c4dff"),
               warning: rgb("#ff9100"), caution: accent, details: grey).at(kind, default: blue)
  // a section that folds in the help is printed open, and it can be long
  block(width: 100%, inset: (left: 10pt, rest: 8pt), radius: 2pt,
        fill: color.lighten(90%), stroke: (left: 3pt + color), breakable: kind == "details")[
    #if title != none { text(weight: "bold", fill: color.darken(20%), title) } \
    #body
  ]
}

#let classification-box(d) = if d.classification != "" {
  align(center, box(stroke: 0.6pt + grey, inset: (x: 3em, y: 0.4em),
    text(size: 10pt, fill: grey.darken(20%), d.classification)))
}

#let page-header(d) = {
  grid(columns: (auto, 1fr), column-gutter: 1em, align: (left + horizon, right + horizon),
    image("/template/resources/textra-logo.png", height: 0.8cm),
    text(size: 8pt, fill: grey.darken(20%))[#d.title #d.subtitle])
  line(length: 100%, stroke: 0.4pt + grey)
}

#let page-footer(d) = context {
  set text(size: 8pt, fill: grey.darken(20%))
  line(length: 100%, stroke: 0.4pt + grey)
  grid(columns: (1fr, auto, 1fr), align: (left, center, right),
    [#d.code · #lower(d.labels.version) #d.version], classification-box(d),
    [#d.labels.page #counter(page).display() #d.labels.of #counter(page).final().first()])
}

#let cover(d) = page(header: none, footer: none)[
  #classification-box(d)
  #v(3cm)
  #image("/template/resources/textra-logo.png", height: 1.4cm)
  #v(2cm)
  #if d.project != "" { text(size: 13pt, fill: accent, upper(d.project)) }
  #v(0.6cm)
  #text(size: 28pt, weight: "bold", d.title) \
  #text(size: 16pt, fill: accent, d.subtitle)
  #v(1.5cm)
  #block(width: 9cm, text(size: 9pt, grid(columns: (auto, 1fr), row-gutter: 0.6em, column-gutter: 2em,
    [#d.labels.code:], [#d.code],
    [#d.labels.version:], [#d.version],
    [#d.labels.app_version:], [#d.app_version],
    [#d.labels.date:], [#d.date],
  )))
  #v(1fr)
  #grid(columns: (auto, 1fr), row-gutter: 0.6em, column-gutter: 2em, text(size: 9pt)[
    #if d.prepared_by != "" [*#d.labels.prepared_by:* #d.prepared_by \ ]
    #if d.approved_by != "" [*#d.labels.approved_by:* #d.approved_by \ ]
    #if d.authorized_by != "" [*#d.labels.authorized_by:* #d.authorized_by]
  ])
]

#let status-sheet(d) = if d.history.len() > 0 {
  align(center, text(size: 13pt, weight: "bold", upper(d.labels.status_sheet)))
  v(0.5em)
  table(columns: (auto, auto, 1fr), inset: 6pt, stroke: 0.5pt + grey, fill: (x, y) => if y == 0 { grey },
    table.header(..(d.labels.version, d.labels.date, d.labels.changes).map(c => text(fill: white, weight: "bold", c))),
    ..d.history.map(h => (h.version, h.date, h.changes)).flatten().map(c => [#c]))
  pagebreak()
}

#let manual(data: none, body) = {
  let d = data
  set document(title: d.title + " " + d.subtitle)
  set text(font: ("Segoe UI", "Arial", "Liberation Sans", "DejaVu Sans"), size: 10pt, lang: d.lang)
  set par(justify: true, leading: 0.6em, spacing: 0.9em)
  set page(paper: "a4", margin: (top: 2.8cm, bottom: 2.6cm, x: 2.2cm),
    header: page-header(d), footer: page-footer(d))

  set heading(numbering: "1.1.1.1")
  show heading.where(level: 1): it => { pagebreak(weak: true); text(size: 16pt, it); v(0.4em) }
  show heading.where(level: 2): set text(size: 13pt)
  show heading.where(level: 3): set text(size: 11.5pt)
  show heading.where(level: 4): set text(size: 11pt)
  show heading.where(level: 5): set text(size: 10.5pt)
  show heading: set block(above: 1.4em, below: 0.8em)

  show figure.where(kind: image): set figure(supplement: d.labels.figure)
  show figure.where(kind: table): set figure(supplement: d.labels.table)
  show figure.caption: set text(size: 8.5pt, style: "italic")
  show figure: set block(breakable: false, above: 1.2em, below: 1.2em)
  show image: it => box(stroke: 0.4pt + luma(200), it)

  set table(stroke: 0.5pt + grey, inset: 5pt, fill: (x, y) => if y == 0 { grey })
  show table.cell.where(y: 0): set text(fill: white, weight: "bold")
  show link: set text(fill: accent.darken(15%))

  cover(d)
  status-sheet(d)
  outline(title: upper(d.labels.contents), indent: auto, depth: 3)
  pagebreak()
  body
}
