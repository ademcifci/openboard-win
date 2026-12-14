// Unit checks for src/notes.ts (Node 23.6+ runs TypeScript directly): node notes-check.mjs
import assert from "node:assert/strict";
import { checklistLines, continueList, toggleChecklist } from "./src/notes.ts";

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
console.log("PASS notes helpers");
