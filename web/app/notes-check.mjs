// Unit checks for src/notes.ts (Node 23.6+ runs TypeScript directly): node notes-check.mjs
import assert from "node:assert/strict";
import { checklistLineIndexes, checklistLines, continueList, notesHtml, prefixLines, toggleChecklist, tokenizeCode, wrapSelection } from "./src/notes.ts";

const rendered = notesHtml("# Plan\n\n- [ ] a\n- [x] b\n\n<img src=x onerror=alert(1)>\n\n[x](javascript:alert(1)) **bold**");
assert.match(rendered, /<h1>Plan<\/h1>/);
assert.equal(rendered.match(/type="checkbox"/g).length, 2);
assert.match(rendered, /&lt;img src=x onerror=alert\(1\)&gt;/);
assert.doesNotMatch(rendered, /<img|javascript:/);
assert.match(rendered, /<strong>bold<\/strong>/);
assert.deepEqual(checklistLineIndexes("intro\n- [ ] a\ntext\n  1. [x] b"), [1, 3]);

assert.equal(toggleChecklist("a\r\n- [ ] one\r\n- [x] two", 1), "a\r\n- [x] one\r\n- [x] two");
assert.equal(toggleChecklist("1. [X] done", 0), "1. [ ] done");
assert.equal(toggleChecklist("- plain", 0), null);
assert.equal(toggleChecklist("- [ ] one", 3), null);
assert.deepEqual(checklistLines("- [x] Ship it\nnote").map((line) => [line.checked, line.text]), [[true, "Ship it"], [null, "note"]]);

const enter = (text, caret = text.length) => {
  const edit = continueList(text, caret);
  return edit && text.slice(0, edit.start) + edit.insert + text.slice(edit.end);
};
assert.equal(enter("- one"), "- one\n- ");
assert.equal(enter("  9) step"), "  9) step\n  10) ");
assert.equal(enter("* [x] done"), "* [x] done\n* [ ] ");
assert.equal(enter("> quoted"), "> quoted\n> ");
assert.equal(enter("- one\n- "), "- one\n");
assert.equal(enter("plain"), null);
assert.equal(enter("- one", 1), null);
assert.equal(enter("- one\n- two", 5), "- one\n- \n- two");
const apply = (text, edit) => text.slice(0, edit.start) + edit.insert + text.slice(edit.end);
const wrapped = wrapSelection("say hello now", 4, 9, "**", "**");
assert.equal(apply("say hello now", wrapped), "say **hello** now");
assert.equal("say **hello** now".slice(wrapped.selectStart, wrapped.selectEnd), "hello");
const empty = wrapSelection("x", 1, 1, "`", "`");
assert.equal(apply("x", empty), "x``");
assert.equal(empty.selectStart, 2);
assert.equal(empty.selectEnd, 2);
const lines = "one\ntwo\nthree";
assert.equal(apply(lines, prefixLines(lines, 5, 5, "> ")), "one\n> two\nthree");
assert.equal(apply(lines, prefixLines(lines, 1, 9, "- [ ] ")), "- [ ] one\n- [ ] two\n- [ ] three");
assert.equal(apply(lines, prefixLines(lines, 0, 4, "## ")), "## one\ntwo\nthree"); // ends after the line break: the next line is not touched
assert.equal(apply("", prefixLines("", 0, 0, "> ")), "> ");
const tokens = tokenizeCode('if (x) { return "<b>hi</b>"; } // done 42\n# note', "js");
assert.deepEqual(tokens.filter((token) => token.kind).map((token) => [token.kind, token.text]),
  [["keyword", "if"], ["keyword", "return"], ["string", '"<b>hi</b>"'], ["comment", "// done 42"], ["comment", "# note"]]);
assert.equal(tokens.map((token) => token.text).join(""), 'if (x) { return "<b>hi</b>"; } // done 42\n# note');
assert.deepEqual(tokenizeCode("let n = 3.5", "rust").filter((token) => token.kind).map((token) => token.kind), ["keyword", "number"]);
assert.deepEqual(tokenizeCode("if true", ""), [{ text: "if true" }]); // no language: plain, as on the desktop

console.log("PASS notes helpers");
