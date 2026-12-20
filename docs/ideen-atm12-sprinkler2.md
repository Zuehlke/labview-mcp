# Ideensammlung 2: Zeit und Tokens nach ATM Lauf 12 und Sprinkler Lauf 2 (2026-12-20)

Ausgewertet aus den Transkripten: ATM Lauf 12 (`docs/cold-build-atm-pc-oo-12.md`, 7 Agenten,
Session `a343dbed`) und Sprinkler Lauf 2 (`docs/cold-build-sprinkler-pc-oo-1.md` §4, 4 Agenten,
Session `adfc83d3`). Skripte: pro Tool-Aufruf Denkzeit davor, Output-Tokens, Antwortgrösse,
Toolzeit. Schätzungen sind als solche markiert; alles andere ist gemessen.

## 1. Wohin die Zeit geht

| ATM 12, Agent | Toolzeit | Output-Tokens | davon für geschriebenes AIXML (Write/Heredoc) |
|---|---|---|---|
| session (kritischer Pfad) | 1.8 min | 43-50 k | ~35 k |
| main | 1.1 min | 44 k | ~30 k |
| store | 0.6 min | 21 k | ~15 k |
| ui | 0.3 min | 17 k | ~11 k |
| tests-store / tests-session | 1.6 / 0.6 min | 24 / 26 k | ~17 / ~15 k |

Sprinkler 2: Toolzeit 0.8-4.1 min pro Agent (main mit vier Renderings und Graft), sonst gleich.
**LabVIEW wartet, das Modell schreibt** - und zwar zu etwa zwei Dritteln AIXML. Der Session-Agent
brauchte 54 s Denkzeit für `Handle Enter.xml` (16 k Zeichen) allein. Zwei Sprinkler-Agenten
schrieben sich ungefragt Python-Generatoren (`make.py`, `gen.py`), die AIXML ausgeben.

## 2. Was ein Agent liest, bevor er schreibt

Jeder Builder lädt zu Beginn 35-60 k Zeichen, die dann in JEDEM folgenden Request mitgelesen
werden (rund 20 Requests pro Agent):

| Quelle | pro Agent | Bemerkung |
|---|---|---|
| `lvai_check_build_contract forBuilder` | 6.6-18.6 k | eingerücktes JSON; die Terminal-Liste jedes VIs als Objekte, der Fehlercluster-Typ voll ausgeschrieben |
| `scripts/aixml-skeletons/README.md` + Skeletons | 10-26 k | jeder Agent `cat`et README (19.7 k) und mehrere Dateien |
| `lvai_aixml_reference node=` | 5-15.7 k pro Aufruf | Volltextsuche über Prosa, siehe 3.2 |
| `BUILDER-RULES.md`, `spec-notes.txt` | 3-10 k | gewollt |

## 3. Hebel, nach Wirkung

### 3.1 AIXML: Ableitbares weglassen dürfen - gemessen 27 % weniger

Über die 42 von Hand geschriebenen AIXML-Dateien beider Läufe (284 k Zeichen):

| Teil | Anteil | ableitbar aus |
|---|---|---|
| `uid_parent` | 11.4 % | der Verschachtelung (die schon heute entscheidet, `CLAUDE.md`) |
| `outputs`, deren Paare alle `Name:uid.Name` sind | 10.7 % | uid und Terminalname |
| durchgereichte Tunnel in jedem Case-Frame | 13.8 % | den Tunneln der Struktur |
| **alle drei zusammen, Überlappung abgezogen** | **27.3 %** | |

*Umgesetzt 2026-12-20 für `uid_parent` und selbstbenannte `outputs` (`Infra/AixmlShorthand.cs`,
`docs/aixml-reference.md` §3 "What the server writes back"); die Frame-Tunnel bewusst NICHT: ein
automatischer Tunnel machte aus einem Draht über eine Diagrammgrenze, den der Composer heute
ablehnt, stillschweigend einen gültigen. Beim Prüfen gegen den Composer gefunden: eine Regel
"`element` nie ableiten" brach `Dequeue Element` (`deq.xml`), das nur EIN `element` hat; sie gilt
jetzt nur für Unbundle und Index Array. Im Lauf gemessen (ATM Lauf 13,
`docs/cold-build-atm-pc-oo-13.md`): `uid_parent` liessen die Agenten ganz weg, die selbstbenannten
`outputs` aber zu 88 % nicht, weil jedes Beispiel, das sie kopieren, sie zeigt - Gewinn -8 %
AIXML pro Element, -2 % Output-Tokens, Zeit im Rauschen. Danach (84efe03f) die Beispiele selbst
kurz geschrieben - Call-Skelette ohne `outputs` mit separater `outputTerminals`-Liste, Skelette,
Referenz-Beispiele, Agent-Beispiele - und erneut gemessen (ATM Lauf 14,
`docs/cold-build-atm-pc-oo-14.md`): 20 statt 1 620 `outputs`, alle übrigen nötig; -25 % AIXML pro
Element gegenüber Lauf 12; 11.0 statt 12.0 min, jeder Agent schneller; Output-Tokens unverändert
168 k (die ~11 k Tokens weniger AIXML gehen im Rauschen unter). Wiederholt (ATM Lauf 15,
`docs/cold-build-atm-pc-oo-15.md`, LabVIEW kalt gestartet): 16 `outputs`, 116 Zeichen pro
Element, 10.5 min ohne LabVIEW-Start, paralleler Teil 5.4 min, Output-Tokens 155 k - zwei Läufe
auf der Kurzform, beide bei oder unter Lauf 12, ohne Stufe. Lauf 16
(`docs/cold-build-atm-pc-oo-16.md`): 112 Zeichen pro Element, 154 k Output-Tokens; 11.6 min, weil
der Session-Testagent 90 s Ruhe auf den Subjekt-Dateien abwartete und den Graft 1.6 min aufhielt;
sechs Agenten in EINER Nachricht gestartet kosteten +47 % Cache-Write ohne Zeitgewinn. Lauf 17
(`docs/cold-build-atm-pc-oo-17.md`), Testagenten laufen sofort oder melden NOT RUN, Spawn wieder
einzeln: 9.4 min ohne LabVIEW-Start (bisher bestes), GRAFT NOW 15 s nach dem Session-Builder,
Cache-Write wieder 0.77 M, Output-Tokens 155 k.*

Vorschlag: ein deterministischer Expansionsschritt vor `lvai_check_aixml`/Composer, der diese
drei Teile ergänzt; der Reader exportiert weiter vollständig. Kein zweites Format (das verwarf
`token-economy.md` §4.4), nur weniger Pflichtattribute. Wirkung (Schätzung): ~25 k
Output-Tokens auf ATM, ~1 min auf dem kritischen Pfad (session schreibt ~35 k AIXML-Tokens).

### 3.2 `lvai_aixml_reference node=` liefert Prosa statt Knotenkarten

`node=conditional,Trim Whitespace,Build Array,And,UDClassInst` ergab 15.7 k Zeichen: Absätze aus
der Korpus-Statistik ("cond appears on 450 tunnels"), denselben Absatz doppelt (Überschrift und
Text), und für `And` "659 passage(s) mention And" - gross/klein wird nicht unterschieden, also
trifft jedes "and". Gebraucht hätte der Agent pro Knoten eine Zeile: `<Node _name="And"
inputs="x:,y:" outputs="x .and. y?:"/>` plus Terminalnamen. Die Tabellen dafür gibt es
(`terminal-names-*.tsv`, Palette-Index). Vorschlag: ein exakter Knotenname liefert zuerst eine
Knotenkarte; Prosa nur auf Nachfrage (`section=`). Schätzung: 70 k Zeichen weniger pro
ATM-Build in den Agenten, und weniger Folge-Lookups.

### 3.3 Vertrag liefert die Terminal-Zeilen fertig

Jeder Builder liest seine Terminals als JSON und tippt sie dann als `<Control>`/`<Indicator>`
wieder ab (1-2 k Zeichen pro VI, mit Fehlercluster-Typ, conIdx, connection, description). Liefert
`forBuilder` (oder `lvai_generate_contract_stubs` als Start-AIXML pro VI) diese Zeilen fertig,
sinken Lesen UND Schreiben; der Slice selbst schrumpft von 18.6 k auf schätzungsweise 6-8 k.

### 3.4 Skeletons gezielt statt ganz

README 19.7 k wird von jedem Agenten ganz gelesen. Der Vertrag kennt pro VI das Muster (Queue,
User Event, Tabelle lesen): ein Feld `skeletons` im Slice, und der Agent liest nur die genannten.
Schätzung: 10-20 k Zeichen pro Agent.

### 3.5 Kritischer Pfad: session teilen

Unverändert seit Lauf 10 offen: `session` schreibt sieben Methoden, `tests-session` und der Graft
warten. Nach Aufrufgraph in zwei Builder teilen (Handle Enter/Menu Selection gegen den Rest).
Schätzung: 2-3 min.

### 3.6 Kleineres

| Punkt | gemessen | Vorschlag |
|---|---|---|
| Graft abgelehnt (`projectChangeWhileParallel`), weil die Test-Agenten < 60 s vorher endeten | 25 s `sleep` + 2 Turns | Graft wartet serverseitig, bis das Fenster abläuft, statt abzulehnen |
| Main-Agent baute ein Helfer-VI, um die VI-Beschreibung zu setzen | 6 Aufrufe, ~3 k Output | `lvai_set_vi_descriptions` in die vi-generator-Roster (seit Lauf 8 offen) |
| Caraya-Agenten schlagen `Define Test`/Assert-Terminals und `class=` nach, einer las `TestTools.cs` | 3-5 Aufrufe pro Agent | tabellengetriebenes Caraya-Skeleton (seit Lauf 9 offen); `class=` in die Caraya-Agentdatei |
| eingerücktes JSON in allen Antworten | 21 % der Zeichen aller lvai-Antworten (2.93 M -> 2.33 M) | vor der Umstellung mit Tokenizer messen (`token-economy.md` §4.2: Leerzeichen-Läufe sind billig) |
| `lvai_run_vi_and_read_values` Harness-Antworten 11-21 k | 48 % weniger kompakt | `token-economy.md` §4.3 (native JSON-Werte) wieder aufnehmen |
| Sprinkler main: vier Renderings des Scaffolds | je 8-11 s + Bild im Kontext | Layout-Kennzahlen aus `lvai_generate_vi` statt Bild, Rendering nur bei `tangled` |

## 4. Reihenfolge

| # | Massnahme | Hebel | Aufwand |
|---|---|---|---|
| 1 | 3.1 AIXML-Expansion | Output-Tokens auf dem kritischen Pfad | mittel |
| 2 | 3.2 Knotenkarten | Kontext jedes Agenten | klein-mittel |
| 3 | 3.3 + 3.4 Vertrag liefert Terminal-Zeilen und Skeleton-Namen | Lesen und Schreiben | klein |
| 4 | 3.6 Roster-Lücken und Caraya-Skeleton | Turns | klein |
| 5 | 3.5 Builder teilen | kritischer Pfad | keiner (Orchestrator) |
