# Rules for every work card (read first)

You refactor ONE file, which the prompt names. The only edit allowed is **Extract Method**:
cut a contiguous block of statements out of a method, paste it unchanged as the body of a new `private` method placed
directly AFTER the method it came from, and put a call where the block was.

Hard rules:
1. Do not change behaviour. Do not reorder statements. Do not rewrite, simplify or "tidy" any expression, string,
   message or comment. Comments move with the code they describe.
2. Do not rename existing variables. Inside the new method, keep the same local names. A value the block read from the
   outer method becomes a parameter WITH THE SAME NAME.
3. Use exactly the method names, parameter lists and return types the card gives. If a card's signature does not
   compile, STOP and report; do not invent a different design.
4. Where the old block did `return X;` out of the outer method, the card says how the new method reports that
   (usually `out SmtTypedTerm result` + `return true;`, and `result = null!; return false;` at the end).
5. Touch no other file. Never touch `tests/`, `build/`, `.github/`, `*.json`, `*.props`.
6. Add no attributes, no `#pragma`, no suppressions, no new types (unless the card defines one), nothing `public` or `internal`.
7. Each new method gets a one-line `/// <summary>` that the card gives.
8. Line numbers in a card refer to the file BEFORE any card of this stage is applied. Apply cards from the BOTTOM of
   the file upward (highest line numbers first), so earlier line numbers stay valid. Find each block by its first and
   last line text, which the card quotes.
9. After all cards: run the build command the prompt gives. Fix only compile errors that come from your own edit
   (a missing parameter, a wrong type). If a fix would need a change outside these rules, STOP and report.
10. Final report: for each card, "done" or "stopped: reason". Nothing else.
