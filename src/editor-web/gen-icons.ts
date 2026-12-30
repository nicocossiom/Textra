// Generates the application's icon dictionary (Theme/EditorIcons.axaml) from Material Design Icons.
// The keys (Mdi.<name>) are the names the application's XAML uses.
import * as m from '@mdi/js';
import { writeFileSync } from 'node:fs';
const n = { Topics: 'FileTreeOutline', Work: 'SourceBranch', Images: 'ImageMultipleOutline', Settings: 'CogOutline', Search: 'Magnify',
  Book: 'BookOpenVariant', Manual: 'BookOpenPageVariantOutline', Section: 'FolderOutline', SectionOpen: 'FolderOpenOutline', Topic: 'FileDocumentOutline',
  Hidden: 'EyeOffOutline', Shared: 'ShareVariantOutline', Image: 'ImageOutline', New: 'FilePlusOutline', Subtopic: 'FileTreeOutline', Rename: 'PencilOutline',
  Delete: 'TrashCanOutline', Collapse: 'CollapseAllOutline', Expand: 'ExpandAllOutline', Sync: 'Sync', Save: 'ContentSaveCheckOutline', WorkItem: 'SourceBranchPlus',
  Review: 'SendOutline', Pending: 'CommentCheckOutline', Publish: 'PackageVariantClosedCheck', Data: 'FileCogOutline', History: 'History',
  Error: 'CloseCircleOutline', Warning: 'AlertOutline', Info: 'InformationOutline', Fix: 'AutoFix', Close: 'Close', Down: 'ChevronDown', Up: 'ChevronUp',
  Right: 'ChevronRight', Left: 'ChevronLeft', PanelLeft: 'DockLeft', PanelRight: 'DockRight', PanelBottom: 'DockBottom', User: 'AccountCircleOutline',
  SignOut: 'Logout', Open: 'FolderOpenOutline', FileImport: 'FileImportOutline', Download: 'CloudDownloadOutline', Window: 'WindowMaximize', Keyboard: 'KeyboardOutline', Palette: 'PaletteOutline',
  Command: 'ConsoleLine', Source: 'LanguageMarkdownOutline', Web: 'Web', Pdf: 'FilePdfBox', Refresh: 'Refresh', External: 'OpenInNew', Copy: 'ContentCopy',
  Cut: 'ContentCut', Paste: 'ContentPaste', Bold: 'FormatBold', Italic: 'FormatItalic',
  CodeBlock: 'CodeBracesBox', InlineCode: 'CodeTags', TableRow: 'TableRow', TableColumn: 'TableColumn', AlignLeft: 'FormatAlignLeft',
  AlignRight: 'FormatAlignRight', AlignCenter: 'FormatAlignCenter', RowAbove: 'TableRowPlusBefore', RowBelow: 'TableRowPlusAfter',
  ColumnBefore: 'TableColumnPlusBefore', ColumnAfter: 'TableColumnPlusAfter',
  Help: 'HelpCircleOutline', Figure: 'ImagePlusOutline', Reference: 'ImageMarkerOutline', Link: 'LinkVariant', View: 'EyeOutline', Record: 'RecordCircleOutline',
  Restore: 'Restore', Editor: 'FileDocumentEditOutline', Key: 'KeyOutline', Preview: 'FileEyeOutline', More: 'DotsHorizontal', Check: 'Check',
  Cloud: 'CloudCheckOutline', NoCloud: 'CloudOffOutline', Update: 'CloudDownloadOutline', Dot: 'CircleMedium',
  Problems: 'AlertCircleOutline', SearchFiles: 'FileSearchOutline', Filter: 'FilterVariant', Grip: 'DragHorizontalVariant', Grid: 'ViewGridOutline',
  List: 'ViewListOutline', Split: 'ViewSplitVertical', SplitDown: 'ViewSplitHorizontal', Team: 'AccountGroupOutline', Comment: 'CommentTextOutline',
  Back: 'ArrowLeft', Forward: 'ArrowRight', Pin: 'PinOutline', Diff: 'FileCompare', Gitlab: 'Gitlab', Github: 'Github', TextSearch: 'TextSearch', Spelling: 'Spellcheck',
  Condition: 'FlagOutline', Plus: 'Plus', Anchor: 'Anchor', Chm: 'BookArrowRightOutline', SharedChapter: 'BookMultipleOutline', Assistant: 'RobotOutline', Person: 'AccountEyeOutline',
  Minus: 'Minus',
  ArrowDown: 'ArrowDown',
  ArrowUp: 'ArrowUp',
  Paragraph: 'FormatParagraph',
  Heading1: 'FormatHeader1',
  Heading2: 'FormatHeader2',
  Heading3: 'FormatHeader3',
  Heading4: 'FormatHeader4',
  Heading5: 'FormatHeader5',
  Heading6: 'FormatHeader6',
  BulletList: 'FormatListBulleted',
  NumberedList: 'FormatListNumbered',
  Variable: 'Variable',
  SharedSnippet: 'ShareVariantOutline',
  Internal: 'NoteEditOutline',
  Tip: 'LightbulbOutline',
  Important: 'MessageAlertOutline',
  Caution: 'AlertOctagonOutline',
  Details: 'ChevronDownBoxOutline',
  Diagram: 'SitemapOutline',
  Sequence: 'SwapHorizontal',
  States: 'StateMachine',
  Classes: 'FileTreeOutline',
  Entities: 'DatabaseOutline',
  Gantt: 'ChartGantt',
  MindMap: 'GraphOutline',
  Timeline: 'TimelineOutline',
  Pie: 'ChartPie',
  Drawing: 'Draw',
  DictionaryAdd: 'BookPlusOutline',
  ArrowExpand: 'ArrowExpand',
  ArrowExpandAll: 'ArrowExpandAll',
  RotateLeft: 'RotateLeft',
  RotateRight: 'RotateRight',
  ArrowBottomRight: 'ArrowBottomRight',
  MagnifyPlusOutline: 'MagnifyPlusOutline',
  MagnifyMinusOutline: 'MagnifyMinusOutline',
  ImageSizeSelectActual: 'ImageSizeSelectActual',
};
const custom = {
  Branch: 'M13,14C9.64,14 8.54,15.35 8.18,16.24C9.25,16.7 10,17.76 10,19A3,3 0 0,1 7,22A3,3 0 0,1 4,19C4,17.69 4.83,16.58 6,16.17V7.83C4.83,7.42 4,6.31 4,5A3,3 0 0,1 7,2A3,3 0 0,1 10,5C10,6.31 9.17,7.42 8,7.83V13.12C8.88,12.47 10.17,12 12,12C14.67,12 15.56,10.66 15.85,9.77C14.77,9.32 14,8.25 14,7A3,3 0 0,1 17,4A3,3 0 0,1 20,7C20,8.34 19.12,9.5 17.91,9.86C17.65,11.29 16.68,14 13,14M7,18A1,1 0 0,0 6,19A1,1 0 0,0 7,20A1,1 0 0,0 8,19A1,1 0 0,0 7,18M7,4A1,1 0 0,0 6,5A1,1 0 0,0 7,6A1,1 0 0,0 8,5A1,1 0 0,0 7,4M17,6A1,1 0 0,0 16,7A1,1 0 0,0 17,8A1,1 0 0,0 18,7A1,1 0 0,0 17,6Z',
  Merge: 'M7,3A2,2 0 0,1 9,5C9,5.79 8.54,6.47 7.88,6.79C8.03,7.62 8.4,8.42 9,9.13C10.38,10.75 12.67,11.67 15.12,11.9C15.39,11.32 16,10.93 16.67,10.93A2,2 0 0,1 18.67,12.93A2,2 0 0,1 16.67,14.93C15.92,14.93 15.26,14.5 14.93,13.89C12.23,13.67 9.65,12.68 7.92,10.83V17.21C8.56,17.53 9,18.2 9,19A2,2 0 0,1 7,21A2,2 0 0,1 5,19C5,18.2 5.44,17.53 6.08,17.21V6.79C5.44,6.47 5,5.79 5,5A2,2 0 0,1 7,3Z',
  FitWidth: 'M2,4 H4 V20 H2 Z M20,4 H22 V20 H20 Z M5,12 L10,7 V11 H14 V7 L19,12 L14,17 V13 H10 V17 Z',
  Quote: 'M3 5H11V13L7 19H4L7 13H3ZM13 5H21V13L17 19H14L17 13H13Z',
};
let s = '<ResourceDictionary xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">\n  <!-- Material Design Icons (Pictogrammers, Apache 2.0), 24 x 24. Generated by src/editor-web/gen-icons.ts. -->\n';
for (const [k, v] of Object.entries(n)) {
  const d = m[('mdi' + v) as keyof typeof m]; if (!d) throw new Error(v);
  s += `  <StreamGeometry x:Key="Mdi.${k}">${d}</StreamGeometry>\n`;
}
for (const [k,d] of Object.entries(custom)) {
  s += `  <StreamGeometry x:Key="Mdi.${k}">${d}</StreamGeometry>\n`;
}
writeFileSync(new URL('../Textra.App/Theme/EditorIcons.axaml', import.meta.url), s + '</ResourceDictionary>\n');
