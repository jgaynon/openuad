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

The private companion repository holds the decompilation, headless parity oracle,
capture probe, recorded battles and evidence-annotated research notes. Native
analysis documents inputs, units, state transitions and edge cases. The runtime
oracle and captures check those observations under specific conditions.

For a discrepancy that affects the current milestone, check the existing native
evidence and the values passed through the OpenUAD interfaces first. Record what
the evidence establishes, then use a narrow runtime probe for any remaining
question. Keep proprietary material in the private repository and express
OpenUAD's implementation contracts and regression fixtures independently.

When the public release is prepared, the formula notes will be rewritten as a
clean-room *spec* (what the model implements and why, with confidence labels, and no
game-derived evidence inline). Until then:

- Implementation in this repository is the source of truth for *what OpenUAD does*.
- The private repository records the native findings, runtime observations and
  remaining uncertainties behind the implementation.

## Reproducing the parity loop

The parity tests here read capture files and vanilla data tables that a contributor
supplies out-of-tree (see the README's "Parity captures and tables" section). Those
files are produced by the private repository's `UadBattleProbe`, which drives a real
game in an isolated sandbox and records battles and decoded saves. Contributors with
access to the private repository and a legal game installation can regenerate them;
the procedure is documented there.
