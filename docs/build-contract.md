# The build contract

A multi-VI application is built by several `labview-*` agents in parallel. Until 2026-11-01 each
agent settled the interfaces it needed for itself. The **build contract** settles them once,
before the first agent starts: one JSON file in the build folder (`build-contract.json`) naming
every VI with its path, owner, builder, connector pane and callees.
`lvai_check_build_contract` checks it before the build and compares the built VIs with it after
each wave.

## 1. Why - the ATM DQMH cold build of 2026-10-31

Five agents, about 30 min wall clock, about 1.7 M tokens (`docs/ideen-schneller-und-weniger-tokens.md`).
Three costs came from interfaces nobody had fixed in advance:

- **Sixteen `lvai_vi_terminals` calls** to read names and types another agent had just chosen.
- **A name clash found by a test run.** A loose `SubVIs\Deposit.vi` and the DQMH module's
  `Account Manager.lvlib:Deposit.vi` shared a file name. The Caraya suite's bare `Deposit.vi`
  call linked to the module's request VI and failed with Error 403681 ("module not running").
  The contract check names this before anything is built (`sameFileName`, `ambiguousCall`).
- **The main VI was the critical path (19 min).** Its agent could not start until every callee
  existed, because it learned their panes by reading them. With the panes in the contract, the
  scaffold can be authored while the callees are still being built. Only the generate step waits.

## 2. The format

```json
{
  "application": "ATM",
  "root": ".",
  "project": "ATM Solution.lvproj",
  "panePattern": 4833,
  "types": {
    "Accounts": "array{cluster{string.Account Number,string.First Name,string.Last Name,double.Balance}}"
  },
  "vis": [
    {
      "path": "SubVIs\\Read Accounts File.vi",
      "builder": "account-subvis",
      "purpose": "Reads the accounts file into the Accounts array.",
      "inputs": [
        {"name": "Accounts File", "type": "path", "conIdx": 0, "connection": "required"},
        {"name": "error in", "type": "cluster{bool.status,int32.code,string.source}", "conIdx": 11, "connection": "required"}
      ],
      "outputs": [
        {"name": "Accounts", "type": "@Accounts", "conIdx": 4, "connection": "recommended"},
        {"name": "error out", "type": "cluster{bool.status,int32.code,string.source}", "conIdx": 15, "connection": "recommended"}
      ]
    },
    {"path": "Libraries\\Account Manager\\Deposit.vi", "owner": "Account Manager.lvlib", "kind": "existing", "builder": "dqmh"},
    {"path": "Automatic Teller Machine (ATM).vi", "kind": "supplied", "builder": "main",
     "calls": ["Account Manager.lvlib:Deposit.vi", "SubVIs\\Read Accounts File.vi"]}
  ],
  "messages": [
    {"name": "Card Inserted", "sentBy": "Automatic Teller Machine (ATM).vi", "handledBy": "Handle ATM Command.vi",
     "when": "Card Simulator changes to TRUE - not when it goes back to FALSE",
     "data": "none - the handler ignores Data",
     "effect": "only in Mode Idle: a card is in, input enabled, Mode Account"}
  ]
}
```

| key | meaning |
|---|---|
| `root` | the folder `path`s are relative to; default the contract's own folder |
| `panePattern` | the pattern of new VIs; default the station's `DefaultConPane`, else LabVIEW's own 4815 - the generator's rule; `stationPaneSource` says which (until 2026-11-18 an INI without the key answered `patternUnknown` and checked no slot). A class member (`owner` ending `.lvclass`) is always checked against 4815, because the class tools re-pane it there |
| `types` | named type literals; a terminal writes `"type": "@Accounts"`. The long state cluster of a CLD application is written once instead of in every VI |
| `kind` | `new` (default): a VI this build creates, held to the house rules. `supplied`: a panel the program is grafted into, with no pane rules. `existing`: made by a scripting tool (DQMH, class providers) or already there; terminals are optional - `callSkeletons` reads them from the file. `test`: a unit test VI |
| `owner` | the `.lvlib` or `.lvclass` the VI belongs to. It makes the qualified name `Owner:File.vi`, which a call must use where the bare name is ambiguous. A `.lvlib` that does not exist yet - found neither in the VI's folder or above it nor under `root` - on a `kind: new` VI is the library the orchestrator creates after the last wave: during the build the VI is LOOSE (stubbed, `callAs` and its Call skeleton the bare name, two such namesakes `sameFileNameTwice`), and `plan` warns `ownerCreatedLater` (section 9b) |
| `builder` | which agent builds it. Two builders in one folder are warned about (CLAUDE.md, "ONE AGENT, ONE OUTPUT DIRECTORY") |
| `calls` | callees, by qualified name, path or bare name. A name matching no contract VI is taken as an installation VI and listed as `externalCall` |
| `messages` | optional: every message - command, event, request - one contract VI SENDS and another HANDLES, one entry each (2026-12-08, section 10). `name`; `sentBy` and `handledBy`, a VI name as `calls` writes it, or an array of them; `when`, the sender's CONDITION (`changes to TRUE`, not `on change`); `data`, what the data carries (`none` is an answer); optional `effect`. `when` and `data` are required: they are what the entry is for |
| `testAgents` | optional (2026-12-25): one entry per agent that only TESTS, `{"builder": "tests-store", "tests": ["Read Accounts.vi", ...]}` - its name and the contract VIs it tests, as `calls` writes them. A builder's name may stand here too when it also tests VIs of others. The VIs named are stubbed even when no VI calls them. Optional `writes` (2026-12-26): the file names of the test VIs it writes. Three agents of ATM run 45 wrote a `Test Error In.vi` and the like, which LabVIEW cannot hold side by side. Without it `slice.testViNames` tells each agent to put its suite's name into every test VI's name. `mode=verify` takes these names too: `exists` or `notBuilt`, no pane compared |
| `typedefs` | optional (2026-12-30): which of `types` are typedefs, `{"Command": "Controls\\Command.ctl"}`, relative to `root`. `lvai_generate_contract_stubs` creates those that do not exist, inner ones first, and lists them in the project; a field `@Command.Command` at the top of a cluster, or a refnum's element, becomes an instance of that typedef. Every terminal of a `new` VI typed `@Command` or `array{@Command}` is bound to it without a `ctl` of its own |
| `classes` | optional (2026-12-31): the classes this build creates, `{"Boiler Log": {"path": "Classes\\Boiler Log\\Boiler Log.lvclass", "fields": "@State.State,path.Log File", "description": "...", "parent": "Device"}}`. `lvai_generate_contract_stubs` creates the missing ones between the typedefs and the stubs, a parent before its children. `fields` are written as for `lvai_create_class`; `@State.State` is a field bound to the typedef `State`, and an enum or cluster field must be one. `parent` is a class of `classes` or a `.lvclass`. Interfaces, accessors and overrides stay with their tools. A member whose class is neither on disk nor here is warned about (`classNotThere`) |
| `notes` | optional (2026-12-30): what EVERY agent must know beyond the general brief - a file nobody may write, a rule of the spec |
| `builders` | optional (2026-12-30): per builder or test agent `{"notes": ..., "folder": ..., "agent": ...}` - what only this one is told, a test agent's folder (default `Tests\<name>`), another agent type than the default (`labview-vi-generator`, or `labview-caraya-unit-test` for one that only tests) |
| terminal | `name`, `type` (the AIXML type literal), `conIdx`, `connection` (`required`, `recommended`, `optional`, or `dynamic` for a class member's dynamic-dispatch class terminal), optional `description`, optional `class` - the `.lvclass` a `ref{UDClassInst}` terminal carries, relative to `root`; a class member's own class terminals need none (section 9f) -, optional `ctl` - the typedef `.ctl` the terminal is an instance of, relative to `root` (2026-12-07): the stub is written BOUND to it, `forBuilder` hands it on as a full path ready for the builder's `ctl=`, its backslashes already `\5C` (since 2026-12-26; two of eight agents of ATM run 46 copied the plain path and were refused), and `mode=verify` holds the built pane to it (section 9) |

Unknown keys are refused by name at every level, for the same reason as in every `casesJson`: a
key dropped in silence has made a test assert the opposite of what was asked.

## 3. What `mode=plan` checks (no LabVIEW)

For every `new` VI:

| rule | why |
|---|---|
| `noErrorIn`, `noErrorOut`, `errorInLabel` | every VI we create carries `error in` (not NI's `error in (no error)`) and `error out` |
| `errorClusterType` | `cluster{bool.status,int32.code,string.source}` on both |
| `errorInNotRequired` | a VI generated new has `error in` required by default (the user's rule of 2026-10-31); another flag the contract STATES is kept and only a warning (issue #294, 2026-12-24) |
| `outputRequired` | an output that is required, or has no `connection` (which LabVIEW reads as required), breaks every caller that leaves it unwired |
| `classUnnamed` | a class-object terminal (`ref{UDClassInst}`) of a VI that is no class member names no `class`: no stub can be written for it (section 9f) and its builder does not know the class. A member's own class terminals carry the owner's class. Since 2026-12-08: until then the first sign was a skipped stub, after `plan` was ok (`docs/cold-build-atm-af-cold-2.md` §3.2) |
| `patternWidened` (warning) | a VI with no `panePattern` whose conIdx exceed the station pattern but fit 4834 is checked against 4834, because the generator widens it by itself |
| `noConIdx`, `pane` | every terminal on a slot of the pattern; inputs on the left edge, outputs on the right; `error in` and `error out` in the bottom corners (`ConnectorPane.Review`, the same verdict as `lvai_connector_pane`) |

Over the whole contract:

| rule | severity |
|---|---|
| `duplicatePath` | error |
| `duplicateQualifiedName` (two files under one owner-qualified name, case-insensitive, e.g. `Device.lvlib:Read.vi` and `device.lvlib:Read.vi`; since 2026-12-13, issue #218) | error |
| `sameFileNameTwice` (two loose VIs with one file name: Error 1051) | error |
| `sameFileName` (owned and loose, e.g. the ATM `Deposit.vi`) | warning |
| `ambiguousCall` | error |
| `callsItself`, `callCycle` | error |
| `installationNamesake` (a palette VI of the same name) | warning |
| `sharedOutputDirectory` | warning |
| `duplicateTerminalName` (one label on two terminals; the message says whether they are an input and an output, or two inputs or outputs - until 2026-12-13 it always spoke of an input and an output), `noType`, `badConnection` | error |
| `unreadableType` (a type literal the composer cannot read - `string[]` for `array{string}`, `dbl` for `double` - in `types` or a terminal, one finding for each mistake with the literal to write; an existing VI's pane is asked for its shape only. Since 2026-12-26: `plan` had passed `string[]`, and the typedefs and stubs failed on it, ATM run 47) | error |
| `testedVi` (a `testAgents` entry naming no contract VI, or several) | error |
| `testViNameTwice` (one test VI name in the `writes` of two test agents, or also a loose VI of the contract) | error |
| `testVisNotNamed` (several test agents, one without `writes`) | warning |
| `duplicateMessage` (two `messages` entries of one name), `messageVi` (a `sentBy`/`handledBy` naming no contract VI, or several) | error |

The answer carries the **waves**. Wave 0 calls nothing in the contract; wave *n* calls only
earlier waves. Everything in one wave can be built in parallel. `callSkeletonsFor` returns a
ready `<Call>` per named VI, written by the same code as `lvai_vi_terminals`, so a caller needs
no export of a callee that does not exist yet.

**`forBuilder` answers ONE builder's part** (`slice`, since 2026-11-18): its VIs' entries as the
contract wrote them (with `callAs` and `fullPath` added), only the named `types` they use, a
`<Call>` for every VI they call, the waves they fall into, and the `messages` its VIs send or
handle - or that a VI it calls handles, which is what a test of that handler drives - each as
the contract wrote it, with `you` (`send`, `handle`, `call the handler`). The application's `waves` and the
warnings about other builders' VIs are left out (`warningsAboutOtherVis` counts them); errors stay,
because a broken contract concerns everyone. An unknown name is refused as `noSuchBuilder` with
the names that exist. A TEST AGENT named in `testAgents` gets `tests` - the entries of the VIs it tests -
with their Call skeletons, types and messages, and `mode=callees` with its name waits until they, and all
they reach, are real. Until 2026-12-25 it was answered `noSuchBuilder` (both test agents of ATM run 41)
and asked for its subjects' builders' slices one by one. Measured over 94 agent runs: the contract file was read whole 59 times at
25 k characters on average, and every builder carried the other builders' VIs for the rest of its
run. A builder asks for its slice and does not read the file.

Since 2026-12-31 `types` holds the types on the terminals of the VIs yours CALL too, `typedefs` the `.ctl` of each (spelled
for `ctl=`) and `calledUse` what a called VI of another builder is for. A supplied VI has no pane in the contract, so
its slice said `types: {}`, and its builder read the whole file with a script (ATM run cold-15).

## 4. What `mode=verify` checks (after a wave)

Each named VI that exists is exported (on the chosen backend, through the export cache) and its
PANE is compared with the contract:
- missing and extra terminals;
- direction, type, conIdx and connection;
- the class of a class-object terminal whose contract entry names one (`class`), by FILE NAME.

**Type: white space around `{ } [ ] ,` is ignored, white space INSIDE a cluster field's label is
not** (since 2026-12-13, issue #222). Until then all white space was stripped, so a contract field
`controlleraddress` matched a saved `controller address` - and a caller's Unbundle By Name of the
contract's field is refused by the composer (`no field 'controller address'`). The error-cluster
recognition of the plan still strips all of it.

**Class: `ref{UDClassInst}` names no class** - a terminal of Pump.lvclass matched a contract
promising Motor.lvclass until 2026-12-13 (issue #221). The pylabview export names each terminal's
class after `</VI>` (`<?lvmcp classes uid=.. names=..?>`), and verify compares its FILE NAME with
the contract's `class` - only for an explicit `class` on a SCALAR class terminal with ONE exported
name. No name (NI's export), several names, or a class member's own terminals (no `class` key)
leave it to the other checks; an equal file name is not proof of the same file in another folder.

**A label twice on one pane - in the contract or in the built VI - is THAT VI's difference**
(`'x' is 2 terminals in the contract (conIdx 0, 1)`), and its pane is not compared further. Until
2026-12-13 (issue #220) the comparison threw, and the whole batch answered `badArguments` with no
result for the VIs that had none; the plan names the contract case as `duplicateTerminalName`.

**A qualified name two entries share is refused as a `vis` selector** (`badArguments`, "name it by
its path", before any export); a path selects its own file. Until 2026-12-13 (issue #218) every
qualified lookup took the FIRST entry, so the contract's order chose which file verify read.

**A literal path is matched BEFORE `\3A` is decoded** (2026-12-13, issue #229). `Meter.lvlib\3ARead.vi`
is a Windows path whose separator and the file name's first two characters spell AIXML's escaped
colon: decoded first, it selected the entry `Meter.lvlib:Read.vi` (`A/Read.vi`) in silence. Now a
selector - or a `calls` entry - containing `\3A` that is the path of one entry and, decoded, the
qualified name of ANOTHER resolves to both and is refused as ambiguous ("write a path with '/' or a
qualified name with ':'"); one that only one reading matches selects that entry (the literal
spelling alone was refused before).

A missing `connection` in the export counts as `required`, as LabVIEW reads it. A `supplied` VI,
or one with no terminals in the contract, is only checked for existence. With `vis` given, a VI
that is not built yet fails the gate. Without it, an unbuilt VI is listed and belongs to a later
wave.

## 5. The workflow

1. **Orchestrator, before any agent:**
   1. Read the spec and the supplied panel once, and save them in the build folder as `spec.txt`
      (the text) and `panel.xml` (`lvai_convert_vi_to_aixml` of the supplied VI). Agents get those
      paths: a PDF read by an agent cost about 139 k characters each time, 40 times in 94 runs.
   2. Write `build-contract.json`.
   3. Run `lvai_check_build_contract mode=plan` until `ok`.
2. **In one message: write typedefs and stubs** with `lvai_generate_contract_stubs` (§9) **and spawn
   the first agent** of the answer's `spawn`. Every VI another contract VI calls gets a stub with
   its pane at its path. Then **spawn every other
   builder, waiting for none, but ONE PER MESSAGE** (§5a) with the prompt `spawn` holds; each starts with `mode=plan forBuilder=<name>`. A VI the tool `skipped` (library or class member, class-typed
   terminal, not `new`) is built first, and its callers wait for it as in the waves below.
3. **At the same time, spawn the main-VI builder** to author its scaffold against the contract.
   It writes AIXML and plans the graft, and generates against its callees' stubs at once (or,
   for a callee without one, once it exists). It grafts BY ITSELF once
   `lvai_check_build_contract mode=callees` answers `ready` (§8b); no message starts it.
4. **After each wave:**
   1. Read the `mode=verify` result in each builder's report; run it yourself only where a report
      has none.
   2. If a VI differs, fix the VI, or change the contract and tell every builder whose VIs call
      it.
   3. Never build the next wave against a VI that differs.
   4. Open NO project between waves. On pylabview a caller resolves its callees by file
      (`projectPath` on the generating call, nothing opened, issue #163), so a next-wave builder
      starts as soon as ITS OWN callees are verified, not when the whole wave is. Until
      2026-12-07 the orchestrator opened the project after each wave, which only NI's converter
      (grpc) needed: it resolves a project VI only once it is loaded.
5. **Test builders** take the contract too, under their name in `testAgents`: their subjects' panes come from it, and their calls
   use the names it prescribes (`callAs`). Since 2026-12-07 they are **spawned with the builders**
   (§9c): each generates its test VIs and runner against its subjects' stubs at once
   (`leaveProjectOpen: true`), takes its expectations from `spec.txt` and the entry's `purpose` -
   a stub has no code to read them from - and runs only once its subjects are real. A suite it
   reports GENERATED, NOT RUN, the orchestrator runs with `lvai_run_caraya_tests` after the
   subject's builder ends and `mode=verify` matched. Until then the test agent waited for the
   built VI.

### 5a. How the agents are spawned, and what the orchestrator does not do (2026-12-21)

**One agent per message, one of each type first** (e.g. main VI, tests-store, then the other
builders and test agents), even where the client's own instructions ask for parallel agents in one
message. The first agent of a type writes the prompt prefix (tools and agent definition) into the
cache, and the later ones read it. Agents spawned in ONE message start together and each write it
again:

| ATM run | spawn | agents that read the prefix | cache write, all agents |
|---|---|---|---|
| 16 | one message | - | 1.15 M |
| 17 | one per message | - | 0.77 M |
| 22 | one per message | 4 of 7 | 0.71 M |
| 23 | one per message | 4 of 7 | 0.75 M |
| 24 | one message | **0 of 7** | **1.09 M** |

Run 16 gained no time from one message; run 24 was faster than run 23, but it also changed the model,
and its spawn message held every agent back until it was written. The shortest gap seen to hit was about 10 s between two agents
of one type; a shorter one is not measured, which is why the types alternate at the start. Check it
with `cache_read_input_tokens` of each agent's first request.
The finding is from run 8 and was lost twice (runs 16 and 24), because this section, the brief and
the tools' notes said "spawn every builder at once" until 2026-12-21.

**There are no prompt files** (since 2026-12-30; this section asked for `prompts\<builder>.md` before).
`mode=plan` answers `spawn` - agent type, order and the whole prompt, two sentences long - and an agent
reads its task as `slice.brief` in the one call it makes first anyway: the rules every builder or test
agent follows, then the contract's `notes`, then its own `builders` entry. WHY: in ATM run cold-7 the
contract was valid at 10:04:54 and the first agent started at 10:06:29. In between stood eleven
`lvai_create_typedef` calls in three messages, the stubs, and seven prompts whose text was nine tenths
the same for every application. The typedefs, the stubs and the project's listing of the same contract
now take ONE call of 11.9 s (11 typedefs, one of them through LabVIEW, 21 stubs), and it runs while the
first agent reads.

**An agent's end is worth a turn only if something follows from it.** The builder runs `mode=verify`
on its own VIs and reports the result. A clean report needs no confirming text, no time stamp and no
second verify: the final `mode=verify` over all VIs covers it. In run 24 ten of the orchestrator's 27
requests only wrote a line to `TIMING.md` and said so. Start and end times are in the transcripts
(`scripts/token-economy/build_profile.py`).

## 6. Measured: the second ATM cold build, 2026-11-01

The same task as on 2026-10-31 (ATM, DQMH), built in `C:\Temp\ATM_DQMH_Cold_3`. It used everything
on the branch:
- the contract;
- the shortened tool descriptions and `CLAUDE.md`;
- compact answers;
- the graft and fixture fixes.

Effort levels and models were unchanged. The figures cover the five builder agents; the
orchestrating session is not counted, in either run.

| | 2026-10-31 | 2026-11-01 |
|---|---|---|
| wall clock, start to delivered | ~30 min | 28 min (incl. 2 LabVIEW crashes, ~7 min lost) |
| contract + spec + panel | - | 2.5 min |
| DQMH module + 4 events | 7.0 min | 3.4 min |
| account + UI subVIs | 7.8 min | 4.6 / 3.5 min (parallel) |
| handlers | 2.5 min | 0.4 min |
| Caraya | 7.5 min, 3 of 4 runs failed | 5.1 min, 41/0 first run |
| main VI (scaffold, graft, drive) | 19.2 min | 24.8 min active, incl. both crashes |
| agent requests | 227 | 169 |
| agent context at first request | 184-218 k | 68-93 k |
| cache-read tokens | 62.6 M | 30.1 M (−52 %) |
| cache-creation + output tokens | 1.64 M | 1.08 M (−34 %) |

**A third run, 2026-11-01 afternoon (`C:\Temp\ATM_DQMH_Cold_4`).** It ran after:
- the queue fix and the composer type guard (`docs/aixml-backends.md`);
- a client restart.

Same agent prompts, same effort levels. One difference favours it: the orchestrator reused its
own contract from the run before (without the main builder's additions), so the contract was not
designed again (about 1.5 min).

| | 10-31 | 11-01 (run 3) | 11-01 (run 4) |
|---|---|---|---|
| wall clock, start to delivered | ~30 min | 28 min | **19 min** |
| DQMH module + 4 events | 7.0 min | 3.4 min | 1.9 min |
| account / UI subVIs | 7.8 min | 4.6 / 3.5 min | 3.7 / 2.4 min |
| handlers | 2.5 min | 0.4 min | 0.4 min |
| Caraya | 7.5 min | 5.1 min, 41/0 | 5.5 min, 46/0 |
| main VI | 19.2 min | 24.8 min (2 crashes) | **16.5 min, no crash, scaffold composed by our composer** |
| main VI requests / output tokens | - | 97 / 101 k | **59 / 93 k** |
| agent requests | 227 | 169 | **140** |
| cache-read tokens | 62.6 M | 30.1 M | **21.0 M (−66 % against 10-31)** |
| cache-creation + output tokens | 1.64 M | 1.08 M | **1.02 M (−38 %)** |

The main VI is still the critical path. Everything else finishes within 10 min of the start.

**What worked (run 3, still true in run 4):**
- Every leaf stage was 2-6x faster.
- No `vi_terminals` round trips for contract VIs.
- No name clash: the loose file VIs were named apart from the module's.
- The fixtures were reset by the tool.
- All agents but the main VI agent stayed under 200 k context throughout.

**What did not:** the main VI is still the critical path (97 requests, 101 k output tokens,
context up to 335 k). Its scaffold, composed by the pylabview composer, crashed LabVIEW twice on
load:
- the error was `DAbort 0x87FB5957: I expected a container refnum here!` in `proptyp3.cpp(970)`;
- the agent suspected the composer's event-data refnum for a Value Change frame on a CLUSTER
  control (Left/Right Buttons);
- the files are kept in `C:\Temp\ATM_DQMH_Cold_3\Scratch\crash\`.

The agent then generated the scaffold through NI's converter (grpc) and the build finished.

The agent's suspicion was wrong. The cause, found by bisecting the document afterwards, is a
queue whose element is an ARRAY: the composer typed `queue out`, `error out` and the Enqueue
behind them as arrays. Fixed the same day; `docs/aixml-backends.md`, "A queue of ARRAYS killed
LabVIEW on load".
Without the crashes the main VI would have taken roughly 17 min.

**Found on the way:**
- `lvai_generate_test` leaves the subject's REQUIRED `error in` unwired (the rule of 2026-10-31
  made it required), and a `setup` VI's too, while answering `ok: true`.
- The DQMH tool's `createdFiles` lists files other agents wrote in parallel (it diffs the
  folder).

## 7. Acceptance, 2026-11-01 - the ATM build of 2026-10-31, over raw stdio

A contract of 31 VIs was derived from that build's own exports (pylabview reader), so it is what
the build actually produced:

| part | VIs | kind |
|---|---|---|
| account SubVIs | 8 | `new` |
| UI SubVIs | 4 | `new` |
| controller VIs | 8 | `new` |
| DQMH request VIs | 4 | `existing`, owner `Account Manager.lvlib` |
| supplied main VI | 1 | `supplied` |
| Caraya test VIs | 6 | `test` |

`calls` come from each export's `Call` targets.

| run | result | time |
|---|---|---|
| `plan` | `ok`, 0 errors. The build kept every house rule. The checks named the 4 owned/loose name pairs (`Deposit`, `Get Balance`, `Verify Account`, `Withdraw`) and that `Find Account.vi` and `ATM Step.vi` sit on 4834. Answered 5 waves | 0.5 s |
| `verify`, all | `ok`, 24 of 24 compared VIs match, 7 checked for existence only | 4.4 s |
| negative control: one type changed, one conIdx moved, one terminal invented | `ok: false`, all three named; the untouched VI beside it still `match` | 0.3 s |
| the ATM clash: `Test Deposit.vi` calling bare `Deposit.vi` | `ambiguousCall`, fix: rename `SubVIs\Deposit.vi` | 0.2 s |

**The first run found two defects, one in the tool and one in the acceptance script.** The tool
defect: before the fix, the `plan` run reported 15 pane errors. Those were conIdx 16-19 checked against the station's 4833,
on the two VIs that sit on 4834. Since then, `plan` follows the generator: a VI without its own
`panePattern` whose conIdx fit 4834 is checked against 4834, and the `patternWidened` warning
says so.

The script defect: it wrote the loose `Get Balance.vi` and the module's `Get Balance.vi` into one
export folder and read the wrong file back. That is the same name clash, one level up, and
`verify` answered it with five `differs`, which is what it is for.

## 8. A project close INSIDE a tool, during a parallel build (2026-11-18)

**Symptom.** The cold ATM rebuild of 2026-11-18 (five agents, one LabVIEW): the user saw a LabVIEW
dialog and pressed Discard. The subagents' transcripts place it at 19:39:14-19:40:15: every lvai
call of every agent stalled for that minute, two of them answered the client "Request timed out",
and all of them went on the moment the dialog was answered. In that minute the dqmh agent's
`lvai_dqmh_place_handler` was closing the project for its source-only strip of Main.vi, while the
account agent regenerated `Deposit To File.vi` - one of the handlers just placed into Main.vi - and
ran its VIs. Nothing was lost (Main.vi was saved at 19:39:38, the handler regenerated and retested
afterwards, every check after 19:46 green), but a modal dialog in a parallel build stalls everyone
and waits for a person.

**Cause.** The `projectChangeWhileParallel` guard (`ParallelCalls`) covered only
`lvai_open_file` and `lvai_close_active_project` called directly. Tools that close the project
INSIDE their own call for a pylabview edit went past it: place_handler and the AF hook tools
(`DiagramCleanup.SourceOnlyInProjectAsync`), and `lvai_graft_diagram`, which closed and reopened the
project twice more in the same build (the main agent reported it).

**Fix.** `ParallelCalls.ProjectChangeRefusalFromInside()` - the same verdict, with the calling tool
itself not counted - is asked before such a close:
- the source-only strip is DEFERRED (`sourceOnly.deferred: true`, the project stays open and
  active, the VI keeps its compiled code for now) and recorded in `DeferredSourceOnly`; the next
  `lvai_close_active_project` WITH `projectPath` for that project strips it (`deferredSourceOnly`) -
  the orchestrator's close after the last wave;
- `lvai_graft_diagram` is REFUSED before it does anything (it also uses the system clipboard); the
  main-VI agent waits and calls it again, which in that build would have passed at 19:43, a minute
  after the last other agent finished.
An agent working alone is unaffected: its own call is not counted. Replayed from the transcripts in
`ParallelCallsTests.The_strip_of_place_handler_in_the_cold_ATM_build_is_put_off`.

**Not changed:** the many other tools that close a project internally (class tools, test
generators, `lvai_wire_dynamic_events`, ...) - they are run by one agent at a time or by the
orchestrator, and were not seen in a parallel build. Which dialog LabVIEW showed was not captured:
the user remembers only that it was LabVIEW's and that Discard ended it.

**Calls that never reach LabVIEW do not count as an overlap** (`ParallelCalls.NotCounted`): the
status reads, the knowledge tools, `lvai_check_aixml`, `lvai_check_build_contract` and, since
2026-11-22, `lvai_audit_files`. In the ATM build of that day the orchestrator ran the closing
`lvai_audit_files` beside `lvai_exec_state` with no agent left running, and its own project close
was refused for the full 60 s window.

### 8a. The timed window became a lock (2026-12-22)

**Symptom.** ATM runs 25 and 26: the main builder got GRAFT NOW after the last report, was refused, and
slept about 30 s with no other agent left. The user asked for a lock that holds exactly as long as it
must.

**What the window was worth.** The guard refused while calls ran AND for 60 s after two calls had
overlapped, as a sign of agents thinking between two calls. Counted over the stored transcripts of this
repository: 68 refusals, 61 from the window and 7 from a call really running. The crash of 2026-11-11 it
was built on had another cause (`docs/labview-crash-signatures.md`, corrected 2026-12-07, but the guard kept
the old reason), and the modal dialog above came while calls ran side by side. It was too weak as well: it
looked once, at the start, so a call that ARRIVED during a graft ran beside it.

**Now** (`ParallelCalls.EnterAsync`):
- a project open, a project close and a graft run ALONE. They wait until the running calls have ended and
  go at once; while they only wait they hold nobody up;
- a call that arrives while one of them runs waits until it is over. Status and knowledge calls,
  `lvai_job_status` and `lvai_ensure_labview` never wait - the last is the way out when a change hangs;
- a change from INSIDE a tool (an open through `projectPath`, the listing of a message class) takes the same
  lock for that moment (`AloneFromInsideAsync`). Several that wait there do not wait for each other;
- neither side waits longer than 45 s, below the 50 s of `LateCalls`; then it is refused with
  `projectChangeWhileParallel`, having done nothing, and names the call it waited for;
- the last minute's overlap decides one thing only: whether the source-only strip is put off
  (`ReasonToDefer`). Nobody waits for that;
- `--call` processes share the lock through `state\project-change.turn`.

**Measured live**, one server, LabVIEW 2026: a graft sent 0.5 s after a generate started when the generate
ended (3.7 s) and answered at 10.5 s; a run sent at 9.0 s, during the graft, answered at 10.7 s and a project
close sent at 9.2 s at 10.9 s. None was refused. In a whole build (ATM run 27,
`docs/cold-build-atm-pc-oo-27.md`) the graft went at once, 11 s after two calls had overlapped.

**What it does not do.** The server cannot tell two callers apart, so it no longer stops an agent that opens
a project in the middle of a build, once a gap between the calls comes. That was the window's side effect,
not a reliable one; the rule is in the agents' instructions.

### 8b. The graft starts when the callees are real, not after the last report (2026-12-22)

**Symptom.** ATM run 28: the scaffold was ready at 10:06:50 and the last callee had been written at 10:06:33,
but the graft started at 10:07:25. The main builder had stopped with "SCAFFOLD READY", and the orchestrator
sent GRAFT NOW only after `store` and `session` had tested and reported. In run 27 the main builder was the
last one, and nothing was lost.

**Why it had been so.** The rule "after the last report" is older than the lock (§8a): a graft beside another
agent's call was refused or did harm. Since the lock the graft runs alone by itself.

**Now** the main builder asks `lvai_check_build_contract mode=callees forBuilder=<its name>` after its
scaffold and grafts on `ready: true`, in one go and with one report:
- `ready` = every contract VI that the builder's VIs reach through `calls`, through other VIs too, exists, is
  no stub and has the promised pane. The builder's own VIs and VIs nobody of its calls do not count;
- DYNAMIC DISPATCH counts (2026-12-25): overrides of a called method in the contract, and the same-named method of a
  class above an override (`Call Parent Class Method`). The hierarchy is read from the `.lvclass` files at every look;
  a same-named member whose class does not exist yet counts as an override. `reachedAs` says why such a VI is waited for;
- a call waits up to 40 s inside the server and looks at the files once a second. It reads no LabVIEW and is
  no call into it, so it never holds up the project lock;
- `notReady` names each open VI with its builder and `stub`, `notBuilt`, `generating`, `broken`, `unreadable` or
  `differs`;
- `generating` and `broken` are what the FILE does not say (`ViVerdicts`, 2026-12-25). In ATM run 43 `ready` came for a
  method that had been written with an undefined Formula Node function: no stub, the right pane, not executable. 13
  test cases failed in two suites and a driver run was refused, all repeated 42 s later. Now a VI is `generating` from
  the start of its lvai_generate_vi (or the whole lvai_generate_vis batch) to the answer, and `broken` while LabVIEW's
  last reading of that very file was not executable. A new version of the file makes it unknown again, and a
  reading that it runs (lvai_exec_state too) drops the verdict - so a VI broken only through ANOTHER VI is
  released by asking for its state once that one is repaired. A VI written without our tools has no verdict.

**What it does not say.** `ready` is about the pane, not the behaviour: a callee's builder may still find a
fault and write it again. The caller keeps its link then (§9). While the main builder's project is open that
write is refused (`staleInMemory`, nothing written), so the builder closes the project right after its checks,
and the agents' rule for `staleInMemory` is now to wait 30 s and call again, twice at most.
A callee that is in no contract (a helper the main builder adds) is its own and exists anyway; what the
helper calls must be in the main VI's `calls`, or `ready` does not wait for it.

**Measured live** (one server, LabVIEW 2026, a panel, a scaffold and one callee); first whole build: ATM run 29, `docs/cold-build-atm-pc-oo-29.md` §2 (`ready` on the first call, no `staleInMemory`, other calls waited about 10 s):

| step | result |
|---|---|
| `callees`, callee a stub, 2 s allowed | `ready: false`, `stub`, after 2.0 s |
| `callees` waiting while the callee is generated | `ready: true` after 1.3 s, 0.9 s BEFORE that generate ended (until 2026-12-25; it waits for the end now) |
| graft sent together with a run of the callee | both `ok`, 6.7 s, `execState 1` |
| the callee written again, the main builder's project still open | `staleInMemory`, nothing written |
| the project closed, the callee written again | `ok`; the grafted VI is executable and answers with the NEW callee |

Until 2026-12-25 `ready` could come before the generating call had ended, because the VI is composed before its
layout and checks. That is how run 43's broken method got through.

**A prompt copied from ATM run 28 or older** still says "two phases, STOP, wait for GRAFT NOW", and an agent
follows it. Write the graft into the one prompt: scaffold, `mode=callees`, graft, bind, checks, close, report.

### 8c. A graft, a swap, a class need no project any more (2026-12-24)

`lvai_graft_diagram` and `lvai_swap_subvis` write the file by default and run beside other calls; only their LabVIEW
route is a project change that runs alone. `lvai_create_class`, `lvai_create_interface`, `lvai_create_accessors`,
`lvai_create_override` and `lvai_set_class_interfaces` need no project either. In a parallel build a builder calls
the first two with `route: "file"` and reports a refusal instead of falling back. §8a and §8b describe the graft as
it was before.

### 8d. Two calls on one class, library or project queue (2026-12-24)

Nothing kept two FILE routes off the same file. Each reads it, changes it and writes it, so of two that overlap
the later write takes the earlier change away. Measured with calls sent at once to one server:

| at once | before | with `OwnerTurn` |
|---|---|---|
| 4 x `lvai_set_class_interfaces`, one class | all `ok`, ONE interface listed | all listed, 1.7 s |
| 8 x `lvai_create_class`, one project | one `IOException`, that class not in the project | all listed, 2.2 s |
| 6 x `lvai_generate_vi`, methods of one class | one failed | all `ok`, 4.4 s |
| 4 x `lvai_create_override`, one class | `ok`, by luck of the timing (2.7 s) | `ok`, one after another, 6.9 s |

A call that edits the class or library in its arguments now has it for the whole call (`OwnerTurn.Editing`); an
edit of a `.lvproj` and the listing of a composed method have the file for that edit. Different classes still run
side by side, also into one project (accessors of 8 classes: 7.5 s before and after). It holds between
processes, so for `--call` and for a second server too. After 5 minutes the answer is `ownerBusy`, nothing done.
A project, class or library that is being written at that moment is read some milliseconds later instead of failing.

**Creating takes the turn too (2026-12-25, `docs/cold-build-oo-station.md` §3).** Before, creations at once into a
`.lvproj` that did not exist yet lost entries although all answered `ok`, and one class created twice at once answered
`ok` twice, one overwriting the other. Now 12 at once were listed in 8 of 8 rounds, and the second creation answers
`alreadyExists`.

**LabVIEW's route of `lvai_create_class`, `lvai_create_interface` and `lvai_create_accessors` runs alone too.** It
opens a throwaway `<name>-loadcheck.lvproj` and later closes the ACTIVE project. Two classes, an interface and a run of
accessors sent at once with `route: "labview"` all answered `ok`, and each round left two throwaway projects open in
the IDE, unsaved, so `lvai_ensure_labview restart: "ifNeeded"` refused with `unsavedChanges`. With the lock of §8a, taken
where that route starts, none is left (two rounds each, 14 s before, 15 s after). The file route needs no lock.

## 9. Measured: a contract stub in place of a callee (2026-12-07)

The question: can every builder start at once, with the callers composed against STUBS written
from the contract's panes, and each stub then replaced in place by its builder's real VI? That
would collapse the waves; the critical path would be the slowest builder, not the sum of the waves.

Fixture `C:\Temp\StubProbe\`, pylabview, LabVIEW 2026 32-bit, nothing of it loaded before:
`Sub\SP Scale.vi` (x, factor, `error in` -> y, `error out`; pane 4833) and `Main\SP Caller.vi`,
which calls it by bare name (found near the caller, no project).

| step | result |
|---|---|
| generate the STUB (y left 0, error passed through) | `ok`, `executable: true` |
| generate the caller against the stub | `ok`, `executable: true`; afterwards nothing of it in memory (`lvai_vis_in_memory`) |
| run the caller, x=2, factor=3 | y = 0 - the stub answers |
| arm A: regenerate `SP Scale.vi` as the REAL VI (x*factor) at the same path, same pane, nothing loaded | `ok` |
| arm A: caller `lvai_exec_state`, then run (2, 3) and (-1.5, 4) | `execState 1`, no linker error; y = 6 and -6. The caller was NOT regenerated, and its file is byte-identical before and after |
| arm B: the caller HELD in LabVIEW (an ActiveX `GetVIReference` from another process; the stub then loaded as its subVI), regenerate the stub | refused, `staleInMemory`, nothing written |

So the link of a caller to a VI whose file is replaced with the SAME connector pane survives
untouched, and the one hazard - LabVIEW serving the old copy - is refused by `lvai_generate_vi`
instead of happening in silence. A caller's generate gate does not keep the callee loaded.

What follows for the workflow, and what is NOT measured yet:

- a caller's executability is checked against the stub, its BEHAVIOUR only once its callees are
  real: a run or a test of a caller belongs after the last callee is in;
- a callee whose pane DIFFERS from the stub's (a builder deviating from the contract) is not
  measured; `mode=verify` per VI is the gate for it;
- a typedef on the pane: measured the same day, below;
- a callee whose library is created after the build: section 9b;
- a callee being written while another agent's `exec_state` loads its caller: measured, section
  9e - no `staleInMemory`, no stale copy;
- a callee that is a CLASS MEMBER, static or dynamic, and a loose callee with a class-object
  terminal: measured 2026-12-08, section 9f;
- a callee in a library that exists during the build, or in a class inside one: measured
  2026-12-08, section 9g;
- the whole workflow in a real build - stubs, every builder and the test agent at once, the
  library after - `docs/cold-build-atm-pc-cold-2.md`: 14.6 min against 27.5 min for run 1;
  with `messages` (section 10) `docs/cold-build-atm-pc-cold-3.md`: 13.0 min, no correction.
  On the Actor Framework design, the class and the message class first and the methods stubbed as
  members, `docs/cold-build-atm-af-cold-2.md`: 20.3 min against 46.7 min for AF run 1.

Productised the same day as `lvai_generate_contract_stubs`: it runs `mode=plan` first and writes
nothing against a contract with errors; it stubs only VIs some contract VI calls, `kind: new`, not
owned, with no class-typed terminal; it never overwrites a file; and it puts each stub on the
pattern the builder's VI will get (`EffectivePattern`: the entry's, the contract's, or the
station's widened to 4834 for a conIdx past 15). A stub's description begins `Contract stub of`,
which LabVIEW keeps as plain text in the file, and `lvai_generate_vi` then treats the path as a
NEW VI (`BulkTools.PanePolicyFor`): the builder's first version gets the new-VI pane rules, and a
stub's blank icon is not kept.

### 9a. A typedef on the pane (measured 2026-12-07)

Fixture `C:\Temp\StubTypedef\` (kept as `tests/LabVIEWMCP.Tests/Fixtures/stub-typedef/`): the same
`SP Scale.vi`, with `factor` bound to `Gain.ctl` (a plain double typedef) in the real VI;
`SP Caller.vi` feeds it from a plain double control.

| arm | result |
|---|---|
| 1: stub with `factor` a PLAIN double, caller generated against it, real VI (bound) generated over it | link kept, `execState 1`, y = 6 and -6. But the caller's file holds NO coercion dot on `factor`, and LabVIEW's sweep draws one: the file route of `lvai_coercion_dots` answered `clean` |
| 2: stub with `factor` BOUND (`ctl=`), caller generated against it, real VI (bound) over it | link kept, y = 6 and -6; the composer wrote the dot at the caller's generation, and the file route and LabVIEW's sweep agree (dot on `factor`, source `Control`, repair `lvai_bind_pane_typedef`) |

The dot itself is right in both arms: a caller generated directly against the real VI draws it
too, because its control is not the typedef. What arm 1 broke was the FILE route: its pane check
(`vi2aixml.py --coercion-dots`, `_compare_slot`) compared the callee's type with the type the
caller saved and saw `double` = `double`, so it read the stale saved dots. Fixed the same day: a
slot bound to a typedef (or unbound) since the save is drift too, `paneCheck` names it
(`'factor' is now typedef Gain.ctl (was no typedef)`), and the tool steps aside to LabVIEW
(`CoercionDotsFileRouteTests.A_callee_terminal_bound_to_a_typedef_since_the_save_makes_the_file_unfit`,
on the arm-1 artefacts). Before the fix the answer was `clean` with no `paneCheck`.

Productised as the terminal key `ctl` (section 2): `lvai_generate_contract_stubs` writes it into
the stub's AIXML when the `.ctl` exists, the composer binds it in the file, and the answer lists
`typedefsBound` per stub - or `typedefsNotBound` with the reason (the `.ctl` not there yet; an
array typedef, which only LabVIEW's Replace binds; a library's typedef was on this list until 2026-12-27). A stub left plain is safe since
the fix above, but its callers' saved dots are only right once they are regenerated or LabVIEW
answers for them. So the typedefs come BEFORE the stubs - with `typedefs` in the contract (2026-12-30) the same call
creates them first.

### 9b. A library that is created after the build (2026-12-07)

CLAUDE.md puts two or more related new VIs into one new library, which the orchestrator creates
after the last wave. A contract that names that library as `owner` from the start - the brief asks
for every VI's owner - made `lvai_generate_contract_stubs` refuse every one of its VIs ("owned"),
so the waves ran one after another again in exactly the build the library rule makes the normal
case, and the builders got `callAs: "Lib.lvlib:X.vi"` for a library nobody had made yet.

Since then an owner that is a plain `.lvlib` (no qualifier chain, no path), named on a `kind: new`
VI and found neither in the VI's folder or above it nor under `root`, is `OwnerCreatedLater`: the
VI is built LOOSE - stubbed, `callAs` and its Call skeleton the bare name - and `plan` warns
`ownerCreatedLater`, once per library since 2026-12-31 (one warning per VI before), with the name it gets once `lvai_create_library` /
`lvai_add_to_library` take it in. Two such VIs of one file name are two loose namesakes during the
build and are refused as `sameFileNameTwice`. A library that exists, a class, and every owner of a
VI the build does not create (`existing`, `test`, `supplied`) keep their owner as before. This is
the build as it already ran without an `owner` key, so nothing new is measured; it is held by
`BuildContractStubTests`.

### 9c. A test VI generated against a stub (measured 2026-12-07)

The question: can the test agent start with the builders - its test VI composed against the
subject's STUB, run once the subject is real - instead of waiting for the subject? Fixture
`C:\Temp\StubTest\`: the contract of 9 (`Sub\SP Scale.vi`) plus a `kind: test` entry
`Tests\Test SP Scale.vi` that calls it, and a minimal `StubTest.lvproj` listing the subject.
pylabview, LabVIEW 2026 32-bit, server driven by `scripts/mcp_drive.py`; nothing opened.

| step | result |
|---|---|
| `lvai_generate_contract_stubs` | the `test` entry's call is enough: `SP Scale.vi` stubbed (the test entry itself `skipped`, kind `test`) |
| `lvai_generate_test` against the stub, 2 cases (2 x 3 = 6, -1.5 x 4 = -6), `leaveProjectOpen: true` | `ok`, route `direct`: the subject called as a static subVI, found by file - no placeholder, no retarget, no project opened; 8.3 s |
| `lvai_generate_caraya_test_runner`, `leaveProjectOpen: true` | `ok`, 6.2 s |
| `lvai_run_caraya_tests` on the stub | 2 tests, 2 failures - the stub answers y = 0 |
| the REAL `SP Scale.vi` generated over the stub | `ok`, `executable: true` |
| test VI `lvai_exec_state`, then `lvai_run_caraya_tests` again | `execState 1`; 2 tests, 0 failures. Test VI and runner NOT regenerated: both byte-identical (MD5) before and after |
| `mode=verify` | `SP Scale.vi` `match` |

So a test VI composed against a stub keeps its link to the subject that replaces it, exactly as a
caller does (9): the test agent can generate its suite while the subject is being built, and only
the RUN waits for the real subject. One thing changes for the test agent: a stub has no logic,
so the expectations cannot be read from the subject's code - they come from the specification
(`spec.txt`, the entry's `purpose`). A run against a stub fails every case that expects a
non-default value; that failure says nothing about the test.

Not measured: a class subject (not stubbed at all, 9), a `setup` VI that is itself still a stub,
and a test run started while its subject is being written (the same `staleInMemory` race as 9).

### 9d. The library at the START instead of the end (measured 2026-12-07; not adopted)

The question: should the orchestrator create the library BEFORE the builders, so the stubs are
members from the start, every caller and test is composed against the qualified name, and nothing
is renamed after the last wave? Fixture `C:\Temp\LibFirst\`: `Scale\LF Scale.vi` and
`Main\LF Main.vi` (calls LF Scale) both `owner: LibFirst.lvlib`, a `kind: test` entry for
LF Scale, a minimal `LibFirst.lvproj`, no library on disk; pylabview, LabVIEW 2026 32-bit,
`scripts/mcp_drive.py`, every answer and extract kept beside the contract (`out*.txt`, `x-*`).

| step | result |
|---|---|
| `lvai_generate_contract_stubs` (library absent, 9b) | `LF Scale.vi` stubbed LOOSE; `LF Main.vi` skipped - nobody calls it |
| `lvai_create_library` with both | library created, members `[]`, `itemFileMissing` for `LF Main.vi`: an UNSTUBBED VI cannot join at the start |
| the same with the stub alone | `ok`; `plan` then answers no `ownerCreatedLater`, and `callAs` / the Call skeleton are `LibFirst.lvlib:LF Scale.vi` |
| `lvai_generate_test` against the MEMBER stub | `ok`, route `direct`, call target `LibFirst.lvlib:LF Scale.vi`, executable |
| real `LF Main.vi` (loose, Call `LibFirst.lvlib\3ALF Scale.vi`) against the member stub | `ok`, executable |
| real `LF Scale.vi` over the member stub, bare `_name` | `ok`; still a member - `LIBN` LibFirst.lvlib and its `VILB` link (flag 2), from `LibraryMembership` (library-creation §5) |
| Main and test `execState`; Main run; Caraya | 1, 1; `doubled` 42 for x 21; 2 tests, 0 failures; `verify` match |
| `lvai_add_to_library` with `LF Main.vi` at the end | file route, 0.8 s; Main `LIBN` + `VILB`, its link to LF Scale stays qualified with `LinkSaveFlag` 0; execState 1, 42 |
| Main regenerated as a member, bare `_name` | owner and `VILB` kept, sibling link qualified, flag 0 (LabVIEW's save writes it bare with 2, library-creation §8a); execState 1, 42; Caraya 2/0 |
| `lvai_add_to_library` `scope: "private"` on the member LF Scale | refused, `itemAlreadyInLibrary` - a member's scope is not changed afterwards |

So it WORKS with today's tools in the order stubs -> `lvai_create_library` with the stubs ->
builders, and it changes nothing that can be measured: the end step it would save is the file
route's 1 s, which rewrites every caller and test in the files (library-creation §8). It costs
three things instead: a VI nobody calls is not stubbed and joins at the end anyway; a private
member must be private from the start (`itemAlreadyInLibrary`), so a test outside the library
could never be composed against it; and a library created after `lvai_generate_contract_stubs`
makes it refuse every VI of that owner ("owned"). The library therefore stays the orchestrator's
step after the last wave (CLAUDE.md). Not measured: the members loaded by a freshly started
LabVIEW - every check above ran in one LabVIEW instance.

### 9e. A callee written while another agent checks its caller (measured 2026-12-07)

The question, left open in 9: a builder regenerates its stub while another builder's
`lvai_exec_state` loads the CALLER, and with it the stub. Would the builder get `staleInMemory`,
or worse, would its generate steps open the stub LabVIEW had just loaded and save it over the new
file (the hazard of issue #163)? Fixture `C:\Temp\RaceProbe\`: `Sub\RP Scale.vi` stubbed from a
contract, `Main\RP Main.vi` (calls it, doubles x) generated against the stub; one server process
driven by `scripts/mcp_drive.py`, as the agents of one session share one.

| step | result |
|---|---|
| `lvai_exec_state` on the caller, then `lvai_vis_in_memory` | `execState 1`; nothing of the fixture in memory afterwards |
| 5 rounds: stub restored, then SENT TOGETHER - the real `RP Scale.vi` generated over the stub and four `lvai_exec_state` on the caller | every call `ok`; generate `executable: true`, never `staleInMemory`; the file the real VI after each round; the caller run x = 21 -> `doubled` 42 every round |

Why it cannot go wrong inside one server: every ActiveX operation passes ONE process-wide gate
(`LabViewCom.ComGate`, since 2026-10-14), and `lvai_exec_state` opens and releases the VI inside
its one operation. So no copy loaded by a check is still held when a generate's
`StaleInMemoryGuard` reads LabVIEW's memory or its later steps open the VI by path.
`staleInMemory` during a build therefore means a HOLDER outside that - a project the orchestrator
left open, the IDE, a second server process - and a retry does not clear it.

The one window left was the composer's own write, which needs no LabVIEW and so passes no gate:
pylabview wrote the target in place, and a check loading the caller at that moment could read a
half-written callee. Since that day `aixml2vi.py` rebuilds into `<target>.part~` beside the target
and renames it over the target (`os.replace`, retried while another process has the file open).
The name of the file written is not in it: the composer's output differs in the same 64 bytes
between two runs of the old in-place write as between the old and the new route
(`RP Scale.vi`, 5 884 bytes). Not measured: a torn read itself - it was never caught in the act.

**The steps AFTER the composer wrote in place until 2026-12-25** (ATM run 40: `callee Get Menu.vi cannot be read: ... Could
not read RSRC 0 Header` in one agent while another generated that VI). A reader that polled the path saw files of 0 bytes and
of part of the length. Every write of a `.vi`, `.vit`, `.vim`, `.ctl` or `.ctt` by the server and every `pylv` rebuild now
goes to `<name>.<id>.part~` beside the target and is renamed over it (`ViSwap`). A target held open for longer than 2 s, a
read-only one or a link is written in place as before. The composer also reads an unreadable callee again
whenever its bytes change, for 10 s at most, and refuses one whose bytes stayed the same for 1 s. Until 2026-12-27 it was six
reads, and one look 0.25 s after a read that found the bytes unchanged ended it: the test of it failed that way in the v4.2.2
release run. Reproduced with a file written in 21 steps: refused 1 of 4 with one pause of 0.7 s, 1 of 4 at 150 ms a step and
4 of 4 at 250 ms; none of these 12 since. A write of 12.6 s is still refused, at 10 s.

**A caller read while its callee is being written** (ATM run 47, 2026-12-26). The write itself is whole, but the callee may
be BROKEN between two versions of it, and the caller's `execState` then is 0 with `ROOT CAUSE: Dependency is broken`. Four
agents searched a sound diagram for 25 to 90 s; a later step's re-read had replaced the facts, so one note blamed the layout.
Now a generate that reads broken looks whether another call is generating a VI it reaches, or wrote one since the read
(`CalleesAtWork`), and reads again when that is done, 25 s at most (`waitedForCalleesMs`). What stays broken only through a
callee says so: `calleesBeingWritten`, or `onlyCalleesBroken` - change nothing, call again when the callee runs.
`lvai_exec_state` names `calleesBeingWritten` too and does not wait. A write time AHEAD of the clock is no sign of work:
the server dates a file rewritten within 15 s ahead on purpose (`docs/labview-state.md` section 6), and the first version
of this wait took 10 to 18 s for it with nobody writing. Measured with two processes, callee started 0 to 1.2 s before its
caller: the caller came back executable in 5 of 5, without having to wait; the wait itself is held by unit tests only
(`CalleesAtWorkTests`).

### 9f. A class member, and a class-object terminal, as a stub (measured 2026-12-08)

Until that day `lvai_generate_contract_stubs` skipped a class member ("a library or class member
as a stub is not measured") and any VI with a `ref{UDClassInst}` terminal, so their callers waited
in waves. Fixtures `C:\Temp\StubClass\`, `StubClassDyn\`, `StubClassMix\`: each a copy of the
`Pump` class of `tests/LabVIEWMCP.Tests/Fixtures/add-to-class/before/` (one field, `Rate`, double,
default 0). The stub `Pump.lvclass:Get Rate.vi` was composed as the member (`_name`
`Pump.lvclass\3AGet Rate.vi`, `class=` the class's path on both class terminals, `Pump in` wired to
`Pump out`, pane 4815); a loose `Use Rate.vi` called it on a class constant; then the real method
(Unbundle `Rate`, plus 2.5) was generated over the stub at the same path.

| arm | stub | real method | result |
|---|---|---|---|
| 1 | static (`required`/`recommended`) | static | `classMembership: listed` at the stub, `alreadyListed` at the real VI; caller `execState 1`, Rate 0 against the stub, 2.5 after - the link kept, nothing regenerated |
| 2 | dynamic (`dynamic` on both) | dynamic | the same: listed, executable, 2.5 |
| 3 | static | dynamic | caller executable, 2.5; and it DISPATCHES to a child (below) |
| 4 | a loose `Pump Rate Text.vi` with a `Pump` input (class by path) | its real version, calling `Get Rate.vi` | `Show Rate.vi`, generated against the stub, `Text` "2.500000" |

Arm 3 left open whether LabVIEW's call node, saved against a STATIC stub, dispatches once the
method is dynamic. Measured the same day (fixture `C:\Temp\StubDispatch\`): a child `Fast
Pump.lvclass` of `Pump` (`lvai_create_class` with the parent), the static stub from the tools, a
loose `Use Rate.vi` composed against it with a `Fast Pump` constant into `Pump in`, then the real
DYNAMIC `Pump.lvclass:Get Rate.vi` (Rate plus 2.5) over the stub and an override `Fast
Pump.lvclass:Get Rate.vi` answering 100, both composed in one pass. `Use Rate.vi` read Rate 100 -
the child's override ran - and all three VIs were `execState 1`, the caller not regenerated. The
stub was not in memory at the run (it would have answered 0), so the caller was loaded from its
file. Whether LabVIEW marks the caller modified on that load is not measured.
So a contract that writes the wrong dispatch kind costs nothing at run time; the stub still takes
the kind the contract writes, and `connection: "dynamic"` is accepted since that day.

Productised the same day:
- a class member (`owner` a plain `X.lvclass`) is stubbed when its class file sits in the VI's
  folder or up to three above it - where the composer and the listing look - and the stub is listed
  in the class (`classMembership` in the answer; a stub whose class does not list it is `failed`).
  The class is a file we write: name it in the contract's `classes` and `lvai_generate_contract_stubs`
  creates it before the stubs (2026-12-31; `lvai_create_class` until then), with no project holding it open;
- a class-object terminal carries its owner's class on a member, otherwise the terminal's new
  `class` key (relative to `root`, or absolute - an installation class such as
  `Message Enqueuer.lvclass` in `vi.lib`, measured in `docs/cold-build-atm-af-cold-2.md` §3.2);
  one with neither, or whose class does not exist yet, is skipped
  with that reason;
- the class wire runs through the stub from the first class input to the first class output of
  the same class, as `error in` to `error out`, so a caller's object passes unchanged;
- a member of a class inside a library (`Lib.lvlib:X.lvclass`) and a member of a library that
  exists during the build: skipped that day, stubbed since the same day's section 9g.

**A class file that cannot be written** (read-only, locked) leaves the stub on disk and answers
`failed` with `classMembership` `classNotWritable` (since 2026-12-13, issue #214; the exception
reached the client as `badArguments` until then). **A RETRY over such a stub LISTS it in its
class** (`stubbed`, `stubOfEarlierRun`, `classMembership` `listed`) and leaves the stub file as it
was; a class still not writable is `failed` again (`classNotWritable`). Until that day the existing
stub was skipped as `exists` with `ok: true`, and its callers were told to proceed against a VI that
reads "library does not claim to own this VI". Only a file recognised as a contract stub is listed
this way; a stub the class lists already, and a real VI at the
path, are skipped as `exists` as before.

Tests: `BuildContractStubTests` (the AIXML, the refusals, the `class` key) and
`ContractClassStubTests` (the tool on a copy of the real `Pump` class: stub written, listed in the
`.lvclass`, LIBN naming the class; the read-only class and its retry).

### 9g. A member of an existing library, and of a class inside it, as a stub (measured 2026-12-08)

Until then both were skipped (9f). Fixture `C:\Temp\StubLib\`: `Lib\Lab.lvlib` holding
`Pump\Pump.lvclass` (the `Pump` class of 9f moved into it), neither with any member VI yet; the
contract names `Lab.lvlib:Pump.lvclass:Get Rate.vi` (static, Rate) and `Lab.lvlib:Scale Rate.vi`
(Rate times ten), and a loose `Use Lab.vi` calls both by their qualified names.

| arm | stub | result |
|---|---|---|
| class inside the library | composed as the member with the whole chain, `_name` `Lab.lvlibAPump.lvclassAGet Rate.vi`; `classMembership: listed`; LIBN `Lab.lvlib`, `Pump.lvclass` | executable; the real method over it kept the listing |
| member of the existing library | composed LOOSE (`_name` the bare file name), then joined to the library in the files by `lvai_add_to_library`'s file route (`OwnerMembershipFileRoute`, verified); lvlib `<Item URL="../Scale Rate.vi">`, LIBN `Lab.lvlib` | executable; the real VI, generated with a bare `_name` over it, kept the membership (`libraryMembership.kept`) |

`Use Lab.vi`, generated against both stubs, read Rate 0 and Scaled 0; after the two real VIs
replaced them, 2.5 and 25 - every VI `execState 1`, nothing regenerated.

Productised the same day:
- a member of a library that exists (`owner` `L.lvlib`, the library found in the VI's folder or any
  folder above it) is composed loose and added to the library through the file route; the answer
  names `libraryMembership`, and a stub the route does not verify is deleted and `failed`
  (`libraryMembership`). The library is a file we write: no project may hold it open;
- a member of `L.lvlib:X.lvclass` is composed with the whole chain and listed in its class, as in 9f;
- still skipped, with the reason: a member of a NESTED library (`A.lvlib:B.lvlib`), a class nested
  deeper than one library, a library not in the VI's folder or above it, and a class that does not
  exist yet - none measured, and the last is the orchestrator's to create first.

Test: `ContractClassStubTests` on `tests/LabVIEWMCP.Tests/Fixtures/contract-stub-lib/` (the
measured `Lab.lvlib` and `Pump.lvclass` before their members): both stubs written, the library and
the class list them, LIBN as above.

## 10. Messages: when the sender sends, and what the data carries (2026-12-08)

The second ATM cold build with stubs (`docs/cold-build-atm-pc-cold-2.md` §3.3) built a main VI
whose producer sent `Card Inserted` on EVERY Value Change of the Card Simulator, with Data
"TRUE"/"FALSE", and a controller whose `Handle ATM Command` ignores Data and inserts a card in Mode
Idle - so taking the card out in Idle would have inserted one. Both VIs matched the contract: the
handler's `purpose` said what a command does, nothing said when the producer sends it. With every
builder starting at once against stubs, such an assumption is made by one side alone, and only the
orchestrator reading both reports caught it. Run 1's contract had avoided it for Enter and the
buttons by writing the condition into a `purpose` - which only the handler's builder reads.

So the contract has a `messages` section (section 2): one entry per message, naming sender,
handler, WHEN it is sent and what its DATA carries. `mode=plan` refuses an entry without `when` or
`data` and one whose sender or handler is no contract VI; `forBuilder` hands each entry to EVERY
builder it concerns - the sender's, the handler's, and the test agent of the handler - so both
sides build against one sentence. The VI agents are told to send exactly then with that data, to
rely on nothing more when handling, and to ask the orchestrator for a message the slice lacks
instead of assuming one.

**Measured in a cold build the same morning** (`docs/cold-build-atm-pc-cold-3.md`): run 2's
contract plus seven `messages` entries. The main builder implemented every entry as written, from
its slice alone, and reported the event and condition for each; `Card Inserted` was sent only on
TRUE with no correction from the orchestrator (run 2 needed one). A drive of the delivered VI
signalled Card Simulator FALSE in Idle and nothing was inserted. Until that day this section said
it was not measured yet.

The check is about agreement, not behaviour - `mode=verify` cannot see whether a producer sends on
the stated condition; the caller's run does, once the callees are real.

## 11. The closing step in one call: `lvai_finish_build` (2026-12-30)

After the last agent of ATM run cold-9 the orchestrator made eleven calls in 2:15 min: a runner over all tests, a shell
listing for the file lists, the project listing, the library, four folder moves, the suite, the Execution States, the
contract's `verify`, an audit. The contract names every file of it. `lvai_finish_build contractPath` does them in one call,
each through the tool that did it before:

1. refused (`notReady`, nothing written) while a contract VI or a test VI in `writes` is missing, or a VI is still a stub;
2. VIs without an owner are listed at target level, every VI directly in a test folder under `Tests`; `existing` ones are left alone;
3. the plain `.lvlib` named as `owner` is created with its VIs - or takes what it lacks - and with the contract's typedefs
   where the contract has ONE library; the virtual folder is the disk folder's name, `Typedefs` for the `.ctl` files.
   Classes, which a contract names only as owners, come through `alsoInLibrary`;
4. `Run All Tests.vi` over the test agents' `writes`, in the folder above them, composed while 2 and 3 run. A `Test *.vi`
   beside them that no `writes` names - an agent split a too wide test VI - runs too and is answered under `addedToSuite`
   (until run cold-11 it was only named, and 24 assertions stayed out of the closing suite);
5. the Execution State of every contract VI, BEFORE the suite: a VI the suite reserves reads 3;
6. the suite, and beside it the panes against the contract.

`ms` gives the time of each step. A failed step ends the call; failing tests and a broken VI are reported together. A second
call after a fix adds only what is missing. It never makes a member private: a test calls it from outside the library. It
does not drive the application.

Measured on run cold-9's VIs: six loose VIs, a typedef and five test VIs into a new library in 19 s, 113 assertions, all
passed; a second call 17 s with nothing added. A copy of the whole finished application (22 VIs, 18 test VIs, 433
assertions) 61 s, of it 38 s the suite; the runner's 14 s run beside the listing since then. Since 2026-12-31 the runner
is written without asking LabVIEW, which had made it and the library wait for each other, and its state is read in step 5:
44.6 s became 31.8 s on one application with two classes (`docs/cold-build-three-apps-1.md` §2). A caller in the
build's `Scratch` folder that stays on an old link is counted (`scratchLeftBroken`), not listed. The audit is not part of it:
every writing tool checks its own file (`InlineAudit`).
