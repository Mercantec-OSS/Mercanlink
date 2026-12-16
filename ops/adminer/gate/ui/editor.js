import { Compartment, EditorState, Prec, StateEffect, StateField } from "@codemirror/state";
import { isLight } from "./theme.js";
import {
  EditorView, Decoration, drawSelection, highlightActiveLine, highlightActiveLineGutter,
  keymap, lineNumbers, rectangularSelection
} from "@codemirror/view";
import { defaultKeymap, history, historyKeymap, indentSelection, indentWithTab } from "@codemirror/commands";
import { PostgreSQL, sql } from "@codemirror/lang-sql";
import { bracketMatching, HighlightStyle, indentOnInput, indentUnit, syntaxHighlighting } from "@codemirror/language";
import { autocompletion, closeBrackets, closeBracketsKeymap, completionKeymap, startCompletion } from "@codemirror/autocomplete";
import { highlightSelectionMatches, searchKeymap } from "@codemirror/search";
import { tags } from "@lezer/highlight";

const studio = EditorView.theme({
  "&": { backgroundColor: "var(--bg)", color: "var(--ink)", height: "100%", minHeight: "0" },
  "&.cm-focused": { outline: "none" },
  ".cm-scroller": { fontFamily: "var(--mono)", fontSize: "14px", lineHeight: "1.65", overflow: "auto" },
  ".cm-content": { caretColor: "var(--accent)", padding: "12px 0" },
  ".cm-line": { padding: "0 14px" },
  ".cm-cursor, .cm-dropCursor": { borderLeftColor: "var(--accent)" },
  ".cm-gutters": { background: "var(--bg)", color: "var(--muted)", borderRight: "1px solid var(--line)" },
  ".cm-lineNumbers .cm-gutterElement": { padding: "0 12px", minWidth: "3.25em" },
  // CodeMirror draws selections behind the line, so the active row must stay translucent.
  ".cm-activeLine": { backgroundColor: "color-mix(in srgb, var(--accent) 8%, transparent)" },
  ".cm-activeLineGutter": { color: "var(--ink)", backgroundColor: "var(--hover)" },
  "&.cm-focused .cm-selectionBackground, .cm-selectionBackground, .cm-content ::selection": {
    background: "var(--selection)"
  },
  ".cm-selectionMatch, .cm-searchMatch": { background: "color-mix(in srgb, var(--apricot) 20%, transparent)" },
  ".cm-searchMatch.cm-searchMatch-selected": { outline: "1px solid var(--apricot)" },
  "&.cm-focused .cm-matchingBracket": { color: "var(--green)", outline: "1px solid var(--green)" },
  ".cm-tooltip, .cm-panels": { backgroundColor: "var(--panel)", border: "1px solid var(--line)", color: "var(--ink)" },
  ".cm-tooltip-autocomplete > ul": { fontFamily: "var(--mono)", fontSize: "13px" },
  ".cm-tooltip-autocomplete > ul > li": { padding: "4px 8px" },
  ".cm-tooltip-autocomplete > ul > li[aria-selected]": { background: "var(--hover)", color: "var(--accent)" },
  ".cm-completionMatchedText": { color: "var(--green)" },
  ".cm-textfield, .cm-button": { background: "var(--bg)", color: "var(--ink)", border: "1px solid var(--line)" },
  ".cm-sqlError": { background: "color-mix(in srgb, var(--red) 12%, transparent)", boxShadow: "inset 3px 0 var(--red)" },
  ".cm-sqlErrorChar": { textDecoration: "underline wavy var(--red)", textUnderlineOffset: "4px" }
});

const colors = HighlightStyle.define([
  { tag: tags.keyword, color: "var(--accent)", fontWeight: "600" },
  { tag: [tags.string, tags.special(tags.string)], color: "var(--green)" },
  { tag: [tags.number, tags.bool, tags.null, tags.typeName], color: "var(--apricot)" },
  { tag: tags.comment, color: "var(--muted)", fontStyle: "italic" },
  { tag: tags.operator, color: "var(--accent)" },
  { tag: tags.invalid, color: "var(--red)" }
]);

const showError = StateEffect.define();
const errorMarker = StateField.define({
  create: () => Decoration.none,
  update(marks, transaction) {
    if (transaction.docChanged) marks = Decoration.none;
    for (const effect of transaction.effects) {
      if (effect.is(showError)) marks = effect.value;
    }
    return marks;
  },
  provide: field => EditorView.decorations.from(field)
});

export function createEditor(parent, { value = "", schema = {}, onRun, onChange } = {}) {
  const scheme = new Compartment();
  const appearance = () => EditorView.darkTheme.of(!isLight());
  const view = new EditorView({
    parent,
    state: EditorState.create({
      doc: value,
      extensions: [
        studio, scheme.of(appearance()), syntaxHighlighting(colors), errorMarker,
        sql({ dialect: PostgreSQL, schema, defaultSchema: "public", upperCaseKeywords: true }),
        lineNumbers(), history(), drawSelection(), rectangularSelection(), highlightActiveLine(),
        highlightActiveLineGutter(), highlightSelectionMatches(), bracketMatching(), closeBrackets(),
        indentUnit.of("  "), indentOnInput(), autocompletion(),
        EditorView.contentAttributes.of({ "aria-label": "SQL-editor", spellcheck: "false", autocapitalize: "off" }),
        Prec.highest(keymap.of([
          { key: "Mod-Enter", run: () => { onRun?.(); return true; } },
          { key: "Ctrl-Space", run: startCompletion },
          { key: "Mod-Alt-l", run: indentSelection }
        ])),
        keymap.of([...closeBracketsKeymap, ...completionKeymap, ...defaultKeymap, ...historyKeymap, ...searchKeymap, indentWithTab]),
        EditorView.updateListener.of(update => {
          if (update.docChanged) onChange?.(update.state.doc.toString());
        })
      ]
    })
  });

  const updateTheme = () => view.dispatch({effects: scheme.reconfigure(appearance())});
  document.addEventListener("studio-theme", updateTheme);
  return {
    get: () => view.state.doc.toString(),
    selection() {
      const { from, to } = view.state.selection.main;
      return view.state.sliceDoc(from, to);
    },
    set(text) {
      const insert = String(text ?? "");
      if (view.state.doc.toString() === insert) return;
      view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert }, selection: { anchor: 0 }, scrollIntoView: true });
    },
    focus: () => view.focus(),
    destroy() {
      document.removeEventListener("studio-theme", updateTheme);
      view.destroy();
    },
    highlightError(position) {
      // PostgreSQL reports a one-based character index. CodeMirror offsets count UTF-16 units.
      const index = Number(position);
      if (!Number.isInteger(index) || index < 1) {
        view.dispatch({ effects: showError.of(Decoration.none) });
        return;
      }
      const { doc } = view.state;
      const text = doc.toString();
      let offset = 0, remaining = index - 1;
      for (const character of text) {
        if (!remaining--) break;
        offset += character.length;
      }
      const line = doc.lineAt(offset);
      const marks = [Decoration.line({ class: "cm-sqlError" }).range(line.from)];
      if (offset < line.to) {
        const length = text.codePointAt(offset) > 0xffff ? 2 : 1;
        marks.push(Decoration.mark({ class: "cm-sqlErrorChar" }).range(offset, offset + length));
      }
      view.dispatch({ effects: [showError.of(Decoration.set(marks, true)), EditorView.scrollIntoView(offset, { y: "center" })] });
    }
  };
}
