# Tasks

A small change: no storage, settings or new dependency. Each behaviour's test is shown to fail with the code broken
on purpose, then the code restored. The design is skipped: there is one decision (S1 below, noted here), and no new
pattern.

- **S1:** a search that matches no dish answers with the category names (`{action: "results", items: [],
  categories: [...], say: ...}`). The categories are on the call's menu version, so they cost no extra read.

## 1. The assistant's answers

- [x] 1.1 Categories for a broad question (S1): `search_menu` with no matching dish returns the categories and a
  `say` to name them and offer one; the prompt rule for broad questions (categories first) and "never say the menu
  is unavailable". Verify: the scenario "What are the options" (an ordering tool test on the Hyderabadi menu), the
  existing search tests unchanged, a prompt test; break proofs (no categories; the old empty `say`).
- [x] 1.2 No choice made for the caller, and each question once: the prompt rules, the missing-choice `ask` answer
  ("pass only an option the caller named; if they did not name one, ask again with the options"), and the read-back
  answer ("ask each once"). Verify: the scenario "A quantity is not a portion" as an ordering tool test (the `ask`
  wording names the options and the rule), prompt tests, the read-back answer test; break proofs.

## 2. The sign-in page

- [x] 2.1 Neutral wording on the sign-in side panel: no trade list, and highlights that fit both business types
  (calls answered, bookings and orders taken, urgent calls flagged). Verify: a web test for the new heading and the
  absence of the trade list; the accessibility test; the web gate.

## 3. Gate and the real call

- [x] 3.1 The full gate: `dotnet build` (0 warnings), `dotnet test`, the web gate, `openspec validate call-polish`,
  with results recorded here.
  - Recorded 2026-11-13: `dotnet build` (0 warnings), 1567 .NET tests, the web gate (TypeScript, lint, 248 Vitest
    tests, the build and its secret scan), and `openspec validate call-polish` pass. Break proofs: 3 for 1.1, 4 for
    1.2 and 1 for 2.1, all caught.
- [ ] 3.2 **Owner:** on the next real call (hosted or through a tunnel), ask "What do you have?", answer a portion
  question with "just one", and confirm the callback number once. Verify, recorded here: the categories are named;
  the portion is asked again; the callback question comes once.
