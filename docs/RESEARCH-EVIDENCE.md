# Research evidence — where the native-evidence side lives

This repository is the clean-room half of the OpenUAD project. It contains only
original code, original documentation and synthetic fixtures. It deliberately
carries **no** game-derived material:

- no decompiled code or disassembly,
- no RVA/address values,
- no decompiled identifiers (class/method/field names from the game's binary),
- no shipped parameter values,
- no battle captures or decoded saves,
- no extracted game assets.

The behavioural formulas implemented in `OpenUad.Core.Battle` and the campaign core
were worked out against the running game. The **evidence** for how each mechanic
behaves — the decompilation, the headless parity oracle, the capture probe and the
recorded battles — lives in a private companion repository (not public), together
with the evidence-annotated copies of the formula notes.

When the public release is prepared, the formula notes will be rewritten as a
clean-room *spec* (what the model implements and why, with confidence labels, and no
game-derived evidence inline). Until then:

- Implementation in this repository is the source of truth for *what OpenUAD does*.
- The private repository is the source of truth for *why* (the recorded behaviour it
  was verified against).

## Reproducing the parity loop

The parity tests here read capture files and vanilla data tables that a contributor
supplies out-of-tree (see the README's "Parity captures and tables" section). Those
files are produced by the private repository's `UadBattleProbe`, which drives a real
game in an isolated sandbox and records battles and decoded saves. Contributors with
access to the private repository and a legal game installation can regenerate them;
the procedure is documented there.
