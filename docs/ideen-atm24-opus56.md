# Ideensammlung 3: Zeit und Tokens nach ATM Lauf 24 mit Opus 5.6 (2026-12-21)

Ausgewertet aus den Transkripten von Lauf 24 (`docs/cold-build-atm-pc-oo-24.md`, Session
`ee04ef61`, 7 Agenten, 9:05 min), verglichen mit Lauf 22 (`cd7d059d`) und Lauf 23 (`c8d62621`).
Paket A (#1, #5, #7) ist seit
2026-12-21 als Regel umgesetzt (`docs/build-contract.md` §5a, Brief, Tool-Antworten), gemessen
in Lauf 25 (`docs/cold-build-atm-pc-oo-25.md`: 29 % weniger Cache-Write, netto 2,5 % weniger gT, Zeit
nicht vergleichbar, weil LabVIEW noch seine Paletten lud, `docs/labview-state.md` §7)
und in Lauf 26 (`docs/cold-build-atm-pc-oo-26.md`: 30 % weniger Cache-Write, netto 8 % weniger gT, 8:49 min;
ohne den LabVIEW-Start von Lauf 24 kein Zeitgewinn); der Rest ist offen. **Gemessen** ist, was in Abschnitt 1 und 2 steht; jede Einsparung in
Abschnitt 3 ist eine **Schätzung** daraus. Lauf 24 ist EIN Lauf.

**Gewichtete Tokens (gT)** machen die Token-Arten vergleichbar, in Input-Token-Äquivalenten:
Input 1, Cache-Read 0.1, Cache-Write 1.25 (5 min, Agenten) bzw. 2 (1 h, Orchestrator), Output 5.
Das sind die üblichen Preisverhältnisse, für Opus 5.6 nicht nachgeschlagen.

## 1. Was Lauf 24 gekostet hat

| | Requests | Output | Cache-Write | Cache-Read | gT |
|---|---|---|---|---|---|
| Agenten, Lauf 22 (Opus 5.5) | 123 | 135 k | 0.71 M | 15.5 M | 3.11 M |
| Agenten, Lauf 23 (Opus 5.5) | 144 | 155 k | 0.75 M | 18.1 M | 3.52 M |
| **Agenten, Lauf 24 (Opus 5.6)** | **67** | **105 k** | **1.09 M** | **7.9 M** | **2.68 M** |
| Orchestrator, Lauf 24, bis zur Lieferung | 27 | 18 k | 0.19 M | 5.3 M | 1.01 M |
| **Lauf 24 gesamt** | 94 | 123 k | 1.28 M | 13.2 M | **3.68 M** |

| Zeit in Lauf 24 | min:s | Anteil |
|---|---|---|
| vor dem Start der sechs Agenten | 2:49 | 31 % |
| paralleler Teil (kritischer Pfad: Main-Scaffold) | 3:20 | 37 % |
| Graft, Drive, Library, Schlussprüfungen | 2:56 | 32 % |

## 2. Befunde

1. **Der Spawn in EINER Nachricht kostete rund 0.35 M unnötigen Cache-Write.** Alle sieben Agenten
   lasen im ersten Request 0 Tokens aus dem Cache. In Lauf 22 und 23 trafen vier von sieben: je
   92 k bei drei vi-generators, 67 k beim zweiten Test-Agenten. Der Bericht zu Lauf 24 nennt den
   Cache-Write nicht. Dasselbe steht schon in Lauf 8, 11, 16 und 17, aber nur dort: Der
   Orchestrator-Brief, `docs/build-contract.md` und die Antwort von `lvai_check_build_contract`
   sagen "spawn every builder at once".
2. **Die Agenten brauchen Klassen und Stubs erst spät.** Vom Spawn bis zum ersten
   Generierungsaufruf vergingen: ui 72 s, tests-session 89 s, store 90 s, tests-store rund 100 s,
   session 147 s, main 177 s. Davor lesen, denken und schreiben sie. Der Orchestrator wartete trotzdem
   LabVIEW-Start (35 s), Klassen (58 s) und Stubs samt Spawn (31 s) ab.
3. **Die sechs Prompts zu schreiben dauerte rund 24 s** (4.8 k Output). Die Agenten starteten erst,
   als die ganze Nachricht fertig war.
4. **Der Klassen-Agent ist teuer für das, was er tut:** 0.31 M gT (12 % aller Agenten) und 51 s für
   rund 30 s Toolzeit. Er führt nur aus, was im Vertrag steht, bringt aber den grössten Präfix mit (117 k).
5. **Der Startkontext ist gross:** vi-generator 94.6 k Tokens, Caraya 69.7 k. Von den 49 bzw. 37
   lvai-Tools im Roster blieben in Lauf 22 bis 24 30 bzw. 24 ungenutzt, geschätzt 27-29 k Tokens
   Schema in jedem Request. Die Agent-Definition des vi-generators hat 101 kB.
6. **Der Schluss sind fünf Orchestrator-Turns ohne Entscheidung:** 82 s, 5.7 k Output, davon
   3.1 k im letzten Turn für Pfadlisten und vier `lvai_move_to_folder`.
7. **Die Agenten lesen viel nach:** Skeletons 145 k Zeichen, `lvai_aixml_reference` 100 k,
   Repo-Dokumente 37 k, dazu 36 k Server-Quellcode, weil tests-store in `TestTools.cs` die
   Assert-Form suchte. Zusammen 46 % aller Tool-Antworten. Das tabellengetriebene
   Caraya-Skeleton ist seit Lauf 9 offen.
8. **Rund die Hälfte des Outputs ist Denken** (105 k Output gegen 140 k sichtbare Zeichen). Der
   Main-Agent dachte vor dem Scaffold einmal 97 s (10.6 k Tokens), das ist der längste Einzelposten auf
   dem kritischen Pfad.

## 3. Massnahmen

Zeit bezogen auf 9:05 min, Tokens auf 3.68 M gT. Die Werte überlappen und dürfen nicht addiert werden.

| # | Massnahme | Zeitgewinn | Tokeneinsparung | Risiko | Aufwand |
|---|---|---|---|---|---|
| 1 | **Gestaffelter Spawn:** zuerst je ein Agent pro Typ (main, tests-store), die übrigen in der nächsten Nachricht. Regel in Brief, `build-contract.md` und Tool-Antwort | 0 | **~0.40 M (11 %)** | sehr klein; gemessen sind Treffer ab ~10 s Abstand, kürzer nicht | klein (Text) |
| 2 | **Agenten VOR Klassen und Stubs starten,** sobald der Vertrag geprüft ist; main zuerst | **1:30-2:00** | ~0 | mittel: Generieren gegen einen fehlenden Stub; ein Aufruf eines Agenten kann das Öffnen des Projekts für die Klassen ablehnen. Braucht ein Signal "Stubs bereit" | klein-mittel |
| 3 | **Klassen aus dem Vertrag durch ein Tool** (`lvai_create_contract_classes`) statt durch einen Agenten | 0:20 (mit #2 fast 0) | **~0.27 M (7 %)** | klein-mittel: Der Vertrag muss Felder, Defaults und Reihenfolge tragen; die Prüfung des Agenten muss ins Tool | mittel |
| 4 | **Abschluss in einem Aufruf** (`lvai_finish_build`): Projektliste, Library, Scope, Ordner, exec_state, Audit, Verify, Caraya | **0:35** | ~0.12 M (3 %) | mittel: Ein Fehler mitten in der Kette lässt einen Teilzustand; braucht Schrittbericht, Wiederaufnahme und `stillRunning` (60-s-Grenze) | mittel-gross |
| 5 | **Prompts, GRAFT NOW und Drive-Schritte als Dateien im Build-Ordner;** der Spawn nennt nur den Pfad | 0:25-0:45 | ~0.18 M (5 %) | klein; der Orientierungsanteil (0:37) fällt nur bei Wiederholungen an, nicht bei einem neuen Projekt | klein |
| 6 | **Schlankes Roster** für Builder nach Vertrag (vi-generator, Caraya) | klein, nicht gemessen | ~0.23 M (6 %), mit halbierter Agent-Definition ~0.35 M (9 %) | **mittel-hoch**: Fehlende Tools führten schon zu Nachbauten von Hand; nur als eigene Builder-Variante, der volle Agent bleibt | mittel |
| 7 | **Keine Turns für Zwischenmeldungen:** Zeitstempel am Ende aus dem Transkript statt `TIMING.md` pro Agent | 0 | ~0.11 M (3 %) | sehr klein; `verify` je Builder muss bleiben (heute beim Agenten) | klein |
| 8 | **Tabellengetriebenes Caraya-Skeleton** und Skeleton-Namen pro VI im Vertrags-Slice | 0:05 pro Builder; Test-Agenten ~0:15, nicht kritisch | ~0.10-0.15 M (3-4 %) | klein; Skeleton muss erzeugt UND ausgeführt sein | klein-mittel |
| 9 | **Skeleton für den Main-Scaffold** (Producer/Consumer, User Event, Klasse im Schieberegister) | 0:15-0:30 | ~0.03 M (1 %) | klein; das Session-Skeleton brachte in Lauf 21 nur 0.2-0.5 min | mittel |
| 10 | **Main-Agent fährt den Drive selbst** (`stepsFile`) und rendert nach dem Graft nicht ohne Befund | 0:15-0:25 | ~0.03 M (1 %) | klein-mittel: Der Agent prüft seine eigene Arbeit; die Erwartungen müssen vom Orchestrator kommen | klein |
| 11 | **Antworten kürzen:** `create_class` (11 k Zeichen), Caraya-Runner (10 k), Run-Werte (bis 28 k), Terminals im Slice | ~0 | ~0.04 M (1 %) | klein; `verbose` bleibt | klein |
| 12 | **Effort `medium`** für ui, store und Tests, danach evtl. main | nur bei main: bis ~0:30 | ~0.04 M (1 %), mit main und session mehr | **hoch, ungemessen**: weniger Denken kann Logikfehler bringen; nur als A/B mit mehreren Läufen | klein |
| 13 | **Session- oder Main-Builder teilen** | 0:00-0:30 | **negativ:** +0.2 bis +0.3 M | mittel: mehr Schnittstellen; main (3:20) und session (2:55) liegen dicht beieinander, ein Split allein bringt fast nichts | klein |

## 4. Empfehlung

| Paket | Inhalt | Erwartung |
|---|---|---|
| **A, sofort** | #1, #5, #7 | ~8:30 min, ~15-19 % weniger gT, praktisch ohne Risiko |
| **B, danach** | #2, #3, #4, #8 | **~6 min**, zusammen mit A ~30 % weniger gT |
| **C, nur mit Messung** | #6, #9, #10, #12 | weitere 5-10 % gT, bis ~1 min |
| nicht empfohlen | #13 | teurer, kaum schneller |

- **#1 zuerst.** Es ist die grösste einzelne Tokeneinsparung und nur eine Textänderung. Der Befund ist seit
  Lauf 8 bekannt und ging in Lauf 16 und 24 wieder verloren, weil er nur in Laufberichten steht.
- **#2 ist der grösste Zeithebel.** #1 und #2 vertragen sich: main startet zuerst, die anderen folgen.
- **Die Untergrenze liegt bei etwa 5:30 min**, solange main allein 3:20 braucht und Graft, Drive
  (ein Szenario wartet 18.5 s auf den Inaktivitäts-Timeout der Aufgabe) und Abschluss seriell sind.
- **Bei einem neuen Projekt** kommt das Schreiben des Vertrags dazu (frühere Läufe: 2.8-4.8 min für
  Vorbereitung und Vertrag). Lauf 24 übernahm ihn von Lauf 23. Dort wäre ein Vertragsgenerator
  vermutlich der grössere Hebel als alles in Paket C.

## 5. Wie messen

Je Paket ein Branch, sonst alles wie Lauf 24, mindestens zwei Läufe: Lauf 19-21 streuten auf
gleichem Stand um 0.7 min. Verglichen werden Zeit pro Phase, gT mit dem `cache_read` des ersten Requests
jedes Agenten, und die Prüfungen aus Lauf 24 §1. Eine Einsparung zählt nur, wenn diese grün bleiben.

## 6. Nachtrag nach Lauf 28 (2026-12-22)

`docs/cold-build-atm-pc-oo-28.md` §4 bewertet die offenen Massnahmen neu (Basis 7:27 min, 3.42 M gT).

- **#4 war zu hoch geschätzt** (0:35). Die Aufrufe gehen inzwischen in EINER Nachricht hinaus; 39 der 51 s waren
  `lvai_create_library` selbst. Erwartet werden noch 0:10-0:15. Den grösseren Teil brächte eine neue
  Massnahme: eine Klasse tritt der Library in der DATEI bei, ohne LabVIEW.
- **#2 bringt höchstens 0:50**, nicht 1:30-2:00: Der LabVIEW-Start entfällt auf einer laufenden Station.
- **Neu:** der Build in einer frischen Session (~0.25 M gT) und der Graft, sobald Scaffold und alle Callees
  echt sind, statt nach dem letzten Bericht (0:35 in Lauf 28).

**Nachtrag nach Lauf 29:** Der frühe Graft (B) ist umgesetzt und lief im ersten ganzen Build. Die offenen Massnahmen
bewertet `docs/cold-build-atm-pc-oo-29.md` §4 neu (Basis 7:11 min, 3.32 M gT); neu dabei ist D1, Main- und
Session-Builder zusammen mit dem Klassen-Agenten starten.
