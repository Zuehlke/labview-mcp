# Cold build: ATM Producer/Consumer with classes and a user event, run 40 (2026-12-25)

Built in `C:\Temp\ATM_25_12_2026_Kalt` with server 11fdf612, Opus 5.6 and LabVIEW 2026 32-bit (nothing of an earlier build in
memory). Unlike runs 37 to 39 NOTHING was reused: spec text, contract, notes, prompts and drive scenarios were written
anew. The orchestrator had read the README of the build of 2026-12-24 (its assumptions), not its contract. ONE run.

## 1. Result

Contract `ok` at the first check, stubs 18/18, 18 VIs match, exec state 54/54, Caraya 32 (store) + 167 (session) assertions
with 0 failures before and after the library, audit without errors (warnings: no description on two classes, added
afterwards, and on four typedefs, left). Drive 30 of 30 and 3 of 3, a shorter one after the library 17 of 17.

- **The gaps of run 38 are closed** (`docs/cold-build-atm-pc-oo-38.md` §2), because contract and prompts name them: a second
  click no longer releases the card button (driven), all eight panel objects have tip strips, and named constants
  show their label.
- **Four VIs outside the contract**: `Open ATM`, `Close ATM`, `Look Up Account`, `Update Balance`. The store builder asked for
  the last two to be private; the class, which is no library member, calls them, so they are public.
- **All class, swap, graft and library steps ran in the file**, with no project opened during the whole build.
- **One drive expectation failed once**: `User Input@Key Focus` read FALSE at the first start (29 of 30) and TRUE in every
  later run with the same logic. The cause was not found.
- **Not checked**: real key-by-key typing, the error dialog itself, and no negative control was run.

## 2. Time

Folder created 08:46:04, delivered 09:02:20.

| phase | run 39 (inputs reused) | run 40 (nothing reused) |
|---|---|---|
| inputs, contract, classes, stubs, prompts, six agents spawned | 1:10 | 4:08 |
| builders, test agents, graft and drive | 4:57 | 9:48 |
| project list, library, folders | 0:36 | 0:42 |
| final checks | 0:42 | 1:38 |
| **total** | **7:25** | **16:16** |

- **Preparation, +2:58**: writing the contract, four typedefs and two classes took until 2:48, stubs and prompts 1:05 more.
- **Agents, +4:51**: the main builder alone decides it. The others needed 3.3 to 5.6 min and ran side by side; from
  08:55:41 on only the main builder worked. Its 9.9 min:

| main builder | from | took |
|---|---|---|
| look-ups, scaffold, two helpers, all executable | 08:50:00 | 3:08 |
| waiting for real callees (it looked at its renders meanwhile) | 08:53:08 | 1:02 |
| first graft, documentation, first drive (29 of 30) | 08:54:10 | 1:47 |
| scaffold drawn again and grafted again, because the layout hid a wire behind the loop border | 08:55:57 | 1:30 |
| both drives, then tests nobody asked for: missing accounts file, close box | 08:57:27 | 2:24 |

  The close box cost four attempts, because `WM_CLOSE` closes a panel without the `Panel Close?` event; `SC_CLOSE` fires it.
- **Final checks, +0:56**: 54 VIs and 199 assertions against 31 and 64.

## 3. Tokens

| | run 39 | run 40 |
|---|---|---|
| agents: requests | 77 | 93 |
| agents: cache write / read | 0.77 / 9.4 M | 1.02 / 14.8 M |
| agents: output | 112 k | 155 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 2.46 M | 3.53 M |
| orchestrator, weighted | 0.70 M | 1.00 M |
| **both** | **3.16 M** | **4.54 M** |

## 4. Tool problems found, fixed the same day (2026-12-25)

The build above ran WITHOUT these fixes; it has not been repeated with them.

1. **`labview-class-generator` has no `lvai_generate_vis` in its roster.** Two builders were told to generate in one call and
   made 17 single `lvai_generate_vi` calls instead. *Granted, and named in the agent's one-pass section.*
2. **`Select` between two enum constants loses the item names.** The Case Structure behind it is refused with
   `string selectors on a NumUInt8 wire`, and into a typedef terminal it leaves a coercion dot. The builder used Case Structures.
   *Fixed in the composer:* `docs/typedef-constants.md`, "What a Select answers".
3. **A callee read while another agent was writing it**: `callee Get Menu.vi cannot be read: ... Could not read RSRC 0 Header`.
   Nothing was written, and the repeat passed. The composer renames a finished file into place (`docs/build-contract.md` §9e),
   but the steps after it (icon, panel, layout, constants, every pylabview rebuild) wrote in place; which of
   them it was that time was not measured. *All of them now write beside the VI and rename (`ViSwap`), and the composer reads
   a callee again while its bytes change.*
4. **The skeleton `text-table-write.xml` ends lines with LF** (its constant is `&#10;`). The store builder copied it, and the
   store tests failed three times until it wrote CR LF. *Both text skeletons write CR LF now; generated, run, and the
   table read back by `text-table-read.xml`.*

`lvai_check_build_contract mode=callees` answered `ready` while that builder was still correcting `Write Accounts.vi`, as
`docs/build-contract.md` §8b says it can: a failure right after `ready` is worth one more run.
