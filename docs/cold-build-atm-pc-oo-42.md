# Cold build: ATM Producer/Consumer with classes and a user event, run 42 (2026-12-25)

Built in `C:\Temp\ATM_25_12_2026_Kalt_3` with the fixes of run 41 (5b45a351), Opus 5.6 and LabVIEW 2026 32-bit. Contract,
notes, prompts and all code were written anew, but by the SAME SESSION that had built runs 40 and 41 and had the report of
run 41 open. One agent (session) listed `C:\Temp\ATM*` while looking for examples and saw file NAMES of a build of
2026-12-11; no file of an earlier build was opened by any agent (checked in the six transcripts). ONE run.

## 1. Result

Exec state 49/49, `mode=verify` 18 match and 0 differ, Caraya 27 cases / 63 assertions (store) and 42 / 130 (session) with 0
failures before and after the library, audit without errors (warnings: 8 typedefs without a description). Drive after the
library 21 of 21. No coercion dot on any subVI call. No project was opened by an agent; the orchestrator's two typedefs
with a typedef inside opened and closed it before the agents started.

After the clock stopped: the close box (goodbye text, card released, ended by itself, panel stays) and a missing
`Accounts.txt` (one error dialog, error 7 with file and call chain, then the same clean end). Both had been left open by
the main builder.

- **Not checked**: real key-by-key typing, a negative control, the message font (14 pt bold in the spec; the supplied panel
  was not changed).
- An amount with more than two decimals is accepted; the file rounds it.

## 2. Time

Folder created 12:03:52, delivered 12:18:33.

| phase | run 40 | run 41 | run 42 |
|---|---|---|---|
| inputs, contract, classes, stubs, prompts, six agents spawned | 4:08 | 3:02 | 4:08 |
| builders, test agents, graft and drive | 9:48 | 8:09 | 8:45 |
| project list, library, folders | 0:42 | 0:24 | 0:14 |
| final checks | 1:38 | 0:55 | 1:34 |
| **total** | **16:16** | **12:30** | **14:41** |

- **Slower than run 41 by 2:11, and the fixes are not what cost it.** The preparation took 1:06 longer: 2:31 for the
  contract (run 41: 2:00), and the prompts were written twice, because the shell refused the first script. The final checks
  took 0:39 longer: 49 VIs instead of 35, 193 assertions instead of 50 tests.
- **The main builder decides the length again**: 8.6 min, the others 2.7 to 7.1. Its first generate came after 4:26 and the
  graft was done at 5:25. The rest is documentation and driving.
- **Its first drive had to be repeated**: 8 of 35 expectations failed. Seven followed from one signal call of 12.1 s, longer
  than the application's own 10 s limit, while five agents used the same LabVIEW. That cost about a minute.
- **It searched the source tree for examples for 107 s** (two recursive `grep` over `experiments` and `scripts`, 81 and 26 s);
  the session builder did the same for 33 s. Looked for: an array of control references, `Key Focus` and `Update While
  Typing?`, class terminals. `experiments` does not ship, so a plugin user's agent finds nothing there.

## 3. Tokens

| | run 40 | run 41 | run 42 |
|---|---|---|---|
| agents: requests | 93 | 94 | 93 |
| agents: cache write / read | 1.02 / 14.8 M | 0.94 / 14.6 M | 0.98 / 14.6 M |
| agents: output | 155 k | 136 k | 149 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 3.53 M | 3.32 M | 3.43 M |
| orchestrator, weighted | 1.00 M | 1.09 M | 1.07 M |
| **both** | **4.54 M** | **4.41 M** | **4.50 M** |

## 4. The six problems of run 41

None came back.

1. `verify` and `callees` see a typedef on an array's element: 18 of 18 match, every waiting agent got `ready` by itself.
2. The graft took a constant whose typedef holds a typedef (`ATM Message`) by the file route, first try. The queue and the
   message stay in the main VI, no helper VIs, and the coercion dot of run 41 is gone.
3. `ctl=` on an array constant: used in `Get Menu.vi`, bound.
4. The clearer message for an unescaped `ctl=` path was not needed.
5. `lvai_set_wire_labels` was used by the session builder.
6. `testAgents`: both test agents got their slice at once and waited with their own name.

## 5. New findings

Reproduced, and FIXED the same day:

1. **The composer crashed on a `<ShiftReg>` without `uid`**: `aixml2vi.py ... in add_shiftreg | StopIteration` instead of a
   message that names the element. Taking the `uid` off eleven kinds of element showed it was not the only one: a loop, an
   Event Structure, a frame and a tunnel ended in a message about a NET ("crosses a diagram boundary", "has no source"). Now
   `lvai_check_aixml` answers `containerWithoutUid` for every element that has others nested in it and no `uid`, before
   anything is composed, and the composer refuses it by the same rule. A leaf without wires (a comment) still needs none.
   A tunnel without `uid` that wrote no `outputs` holds nothing and keeps the message about its net.
2. **`lvai_describe_class` did not see a typedef on an ARRAY's element**: `paneTypedefs: []` for `Read Accounts.vi` and
   `Write Accounts.vi`, which `verify` matches against that typedef. The same gap as run 41's no. 1, in another tool.
   Now `{"terminal": "Accounts", "typedef": "Account.ctl", "arrayElement": true}`. `savedPaneTypedefs` of
   `lvai_bind_pane_typedef` had its own copy of the rule and the same gap; both read through one function now.

Reported by an agent, not looked into:

3. The strings in an array constant of clusters are drawn one character wide (`Get Menu.vi`); the values are right.

And one of our own: **the first close-box check was wrong, not the VI.** `WM_CLOSE` posted to a panel closes it past the
`Panel Close?` event; the close box sends `SC_CLOSE` (`docs/running-vi.md`, "The close box").
