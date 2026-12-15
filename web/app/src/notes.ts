// Task notes helpers, ported from the desktop's ChecklistText and ListContinuation.
import { micromark } from "micromark";
import { gfm, gfmHtml } from "micromark-extension-gfm";

/** Notes as HTML. micromark escapes raw HTML and drops unsafe link protocols, so peer-synced text stays inert. */
export const notesHtml = (notes: string) => micromark(notes, { extensions: [gfm()], htmlExtensions: [gfmHtml()] });

/** Line index of each checklist item, in order (matches the preview's check boxes when the counts agree). */
export const checklistLineIndexes = (notes: string) =>
  checklistLines(notes).flatMap((line, index) => (line.checked === null ? [] : [index]));

const box = /^(\s*(?:[-*+]|\d+[.)])\s+\[)([ xX])(\].*)$/;

/** The checklist state of each line (null when the line is not a checklist item) and its text after the box. */
export function checklistLines(notes: string) {
  return notes.split(/\r\n|\r|\n/).map((line) => {
    const match = box.exec(line);
    return match ? { checked: match[2] !== " ", text: match[3].slice(1).trim(), line } : { checked: null, text: line, line };
  });
}

/** The notes with the box on line `index` flipped, or null if that line is not a checklist item. Keeps line endings. */
export function toggleChecklist(notes: string, index: number): string | null {
  const separator = notes.includes("\r\n") ? "\r\n" : notes.includes("\r") ? "\r" : "\n";
  const lines = notes.split(/\r\n|\r|\n/);
  const match = index >= 0 && index < lines.length ? box.exec(lines[index]) : null;
  if (!match) return null;
  lines[index] = match[1] + (match[2] === " " ? "x" : " ") + match[3];
  return lines.join(separator);
}

const listMarker = /^([ \t]*)(?:([-*+])|(\d{1,9})([.)]))[ \t]+(\[[ xX]\][ \t]+)?/;
const quoteMarker = /^[ \t]*(?:>[ \t]?)+/;

/**
 * What Enter does on a Markdown list or quote line (caret at `caret`, no selection): start the next item, or end
 * the list when the item is empty. Null means Enter should just insert a line break.
 */
export function continueList(text: string, caret: number): { start: number; end: number; insert: string } | null {
  if (caret < 0 || caret > text.length) return null;
  const lineStart = text.lastIndexOf("\n", caret - 1) + 1;
  const found = text.indexOf("\n", caret);
  const lineEnd = found < 0 ? text.length : found;
  const line = text.slice(lineStart, lineEnd);
  let marker: string;
  let length: number;
  const list = listMarker.exec(line);
  if (list) {
    length = list[0].length;
    marker = list[1] + (list[2] ?? `${Number(list[3]) + 1}${list[4]}`) + " " + (list[5] ? "[ ] " : "");
  } else {
    const quote = quoteMarker.exec(line);
    if (!quote) return null;
    length = quote[0].length;
    marker = quote[0].endsWith(" ") ? quote[0] : quote[0] + " ";
  }
  if (caret < lineStart + length) return null; // Enter inside the marker is just a line break
  if (!line.slice(length).trim()) return { start: lineStart, end: lineEnd, insert: "" }; // an empty item ends the list
  return { start: caret, end: caret, insert: "\n" + marker };
}

/** One edit to a notes field: replace text[start, end) with insert, then select [selectStart, selectEnd). */
export type NotesEdit = { start: number; end: number; insert: string; selectStart: number; selectEnd: number };

/** Wraps the selection (or nothing) in before/after, as the desktop toolbar's Bold, Italic and Code do; the text stays selected. */
export function wrapSelection(text: string, start: number, end: number, before: string, after: string): NotesEdit {
  const insert = before + text.slice(start, end) + after;
  return { start, end, insert, selectStart: start + before.length, selectEnd: start + insert.length - after.length };
}

/** Puts a prefix at the start of every line the selection touches (Heading, Quote, Checklist); the lines stay selected. */
export function prefixLines(text: string, start: number, end: number, prefix: string): NotesEdit {
  const first = text.lastIndexOf("\n", start - 1) + 1;
  // A selection that ends right after a line break does not touch the next line.
  const lastChar = end > start && text[end - 1] === "\n" ? end - 1 : end;
  const next = text.indexOf("\n", lastChar);
  const last = next < 0 ? text.length : next;
  const insert = text.slice(first, last).split("\n").map((line) => prefix + line).join("\n");
  return { start: first, end: last, insert, selectStart: first, selectEnd: first + insert.length };
}

export type CodeToken = { text: string; kind?: "comment" | "string" | "number" | "keyword" };

// The desktop's rules (MarkdownPreview.CodeTokens), applied line by line.
const codeTokens = new RegExp(
  String.raw`(?<comment>//.*$|#.*$|--.*$)|(?<string>"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*')|(?<number>\b[0-9]+(?:\.[0-9]+)?\b)|(?<keyword>\b(?:async|await|break|case|class|const|continue|def|else|enum|export|false|fn|for|func|function|if|impl|import|in|let|match|mod|mut|new|null|pub|return|self|static|struct|switch|throw|true|try|type|use|var|void|while)\b)`, "g");

/**
 * Splits code into plain and coloured pieces. The pieces are plain text, to be set as text nodes (never as HTML), so
 * nothing in the code can become markup. Without a language, or on a very long line, the line is left plain.
 */
export function tokenizeCode(code: string, language: string): CodeToken[] {
  const out: CodeToken[] = [];
  code.split("\n").forEach((line, row) => {
    if (row) out.push({ text: "\n" });
    if (!language.trim() || line.length > 10000) { out.push({ text: line }); return; }
    let index = 0;
    for (const match of line.matchAll(codeTokens)) {
      if (match.index > index) out.push({ text: line.slice(index, match.index) });
      const kind = (["comment", "string", "number", "keyword"] as const).find((name) => match.groups![name] !== undefined)!;
      out.push({ text: match[0], kind });
      index = match.index + match[0].length;
    }
    if (index < line.length) out.push({ text: line.slice(index) });
  });
  return out.filter((token) => token.text);
}
