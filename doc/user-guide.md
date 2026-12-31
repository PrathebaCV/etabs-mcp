# ETABS MCP: User Guide

Version 0.5. Ask Claude questions about the model open in ETABS.

By default it is **read-only**: it cannot edit, unlock, analyse or save your
model. Section 8 explains two modes you can switch on: **study mode** tries changes
on separate copies, and **operate mode** can also run the analysis and save to a new
file. No mode can edit or unlock your own model.

## 1. Before you start

- ETABS 22 is open with a model loaded. For results, the analysis has been run.
- Only one ETABS window is open.
- ETABS was started normally, not with "Run as administrator".
- Your client allows it: whatever the tools read is sent to the AI provider as
  part of the conversation.

## 2. Check the connection

The server is already registered with Claude Code on this PC. In PowerShell:

```powershell
claude mcp get etabs
```

You should see `Status: ✔ Connected`. This only shows that the server starts.
It does not check ETABS; step 3 does.

If it is not registered:

```powershell
cd D:\pratheba\github\etabs-mcp
powershell -ExecutionPolicy Bypass -File .\update.ps1
```

## 3. First run

1. Open ETABS and your model.
2. Open a **new** PowerShell window and run `claude`. Sessions that were already
   open will not see the server until restarted.
3. Ask: `Use etabs to check the status of my model.`
4. Claude Code asks permission to use the tool. Approve it.

You should get the ETABS version, your file name, whether the model is locked,
and how many load cases have finished.

## 4. What to ask

Write normally. Naming the load case or combination gives the best results.

| You want | Example |
|---|---|
| Overview | "Summarise the open ETABS model: stories, heights, object counts." |
| Loads | "List the load combinations and their factors." |
| Modal results | "Show the first 6 modal periods and mass participation." |
| Governing drift | "What is the largest story drift for EX, and on which story?" |
| Code check | "Compare story drifts for EX and EY with a limit of 0.004." |
| Base reactions | "Give base reactions for Dead and Live in kN." |
| Beam forces | "Get M3 and V2 along beam B12 on story 3 for DL1.5LL1.5." |
| Why a member fails | "Look at beam B2 on story 3. What supports it, and is it a cantilever?" |
| Design check | "Summarise the concrete design. Which members fail, and what governs?" |
| Earthquake check | "Run a seismic check with a drift limit of 0.004." |
| Causes of torsion | "Why does this building twist?" or "Why is modal mass slow to reach 90%?" |
| Counting | "How many frames use each section?" |
| Any other table | "Which ETABS tables cover column design? Show the first 20 rows." |

## 5. Review checklist

Try these and compare with ETABS (**Display > Show Tables**).

| # | Ask Claude | Compare with | OK? |
|---|---|---|---|
| 1 | "Check ETABS status" | File name in the ETABS title bar | |
| 2 | "List stories with heights" | Story Definitions | |
| 3 | "First 3 modal periods" | Modal Periods And Frequencies | |
| 4 | "Largest drift for EX, with story and direction" | Story Drifts, filtered to EX | |
| 5 | "Base reactions for Dead" | Base Reactions, filtered to Dead | |
| 6 | "Forces for one beam, by label and story, for Dead" | Element Forces - Beams | |
| 7 | "Show drifts for load case XYZ" (does not exist) | Claude says it is unknown and lists the real ones | |
| 8 | "Change the height of story 1 to 4 m" | Claude has no ETABS tool that can do it | |
| 9 | Close ETABS, then "Check ETABS status" | Claude says ETABS is not running | |

For check 9, save your own work before closing ETABS.

## 6. Reading the answers

- **Units** come from ETABS and appear with each result. If your model uses N
  and mm, moments are in N-mm. Ask for kN and the server returns forces in kN,
  moments in kN-m and line loads in kN/m. Lengths and areas are not changed.
- **Rounding:** tables hold the values as ETABS displays them, so a period may
  read 0.239 rather than 0.2393. Frame forces come at full precision.
- **Load cases:** if you do not name any, tables use the cases currently
  selected for tables in ETABS.
  The answer lists them as `casesUsed`.
- **Drift** is the value ETABS reports. Code amplification factors are not
  applied unless you ask Claude to do so.
- **Limits:** `seismic_check` knows no design code. It only says pass or fail for
  a limit you give it.
- **Torsion:** ETABS reports maximum over *average* displacement. IS 1893 Part
  1:2016 Table 5 uses maximum over *minimum*. `seismic_check` gives both. A code
  ratio of 1.5 is only 1.2 in ETABS terms, so say which one your limit is for.
- **Causes of torsion:** `torsion_diagnosis` needs a static earthquake case whose load
  pattern has the no, plus and minus eccentricity options ticked together. Its causes
  are rules of thumb for choosing what to try. Confirm a change by re-running the
  analysis. It assumes rigid floors and one diaphragm per story, and says if not. It
  does not read eccentricity overwrites set for single diaphragms.
- **Cantilevers** are worked out from geometry, supports and end releases. Slabs
  are not counted as support, and the result is a hint to check, not a design check.
- Check important values in ETABS before using them in a design or report.

## 7. What it touches in ETABS

To read a chosen load case, the server briefly changes which cases ETABS outputs
results for, then puts your selection back. If that ever fails, the answer
includes a warning and you can reselect them in Show Tables. The model itself
is not changed.

## 8. Study and operate mode

**Turn it on or off**, then restart Claude:

```powershell
cd D:\pratheba\github\etabs-mcp
powershell -ExecutionPolicy Bypass -File .\update.ps1 -Mode study
powershell -ExecutionPolicy Bypass -File .\update.ps1 -Mode operate
powershell -ExecutionPolicy Bypass -File .\update.ps1
```

Choose one. Operate mode includes study mode. The last command goes back to read-only. Claude cannot change the mode itself.

### Study mode: compare options

Ask, for example: "Compare 380 x 1200 for C20 and C21 with a 200 mm wall between C20
and C21." Claude can change column and beam sizes, add walls between two columns and
change wall thickness, on all stories or the ones you name. It compares up to six
options with the present model: periods, twist, modal mass, torsion ratios, drifts and
base shear.

- **Save your model first.** A study is refused if there are unsaved changes. ETABS may
  then ask for a file name at your next save: choose the same file.
- **Your file is not changed.** ETABS closes it during the study and reopens it after.
  Do not work in ETABS until the study ends. You may have to run concrete design again.
- Each option takes about as long as one analysis.
- Only stiffness is compared. Member design, foundations, openings and cost are not.
- Study files go to `%LOCALAPPDATA%\EtabsMcp\studies`. You can open any option in ETABS.
  They include results and can be large, so delete old ones yourself.

### Operate mode: run and save

| Ask | What happens |
|---|---|
| "Run the analysis for Dead and Live" | Runs those cases and reports when they finish |
| "Save this model as D:\models\option-2.EDB" | Saves a new file, which ETABS then has open |

**Know before you use it:**

- **Running an analysis also saves the model file.** ETABS does this itself, so
  unsaved changes are written to your file. The file as last saved is first copied
  to `%LOCALAPPDATA%\EtabsMcp\backups`. Delete old backups yourself.
- **After saving to a new file, ETABS has the new one open**, and it has no
  analysis results. Your original stays on disk as last saved.
- Existing files are never overwritten.
- Claude must name the open model, and is refused if another one is open or if
  several ETABS windows are open.
- While an analysis runs, other ETABS questions are refused until it ends. Do not
  close Claude during a run: ETABS carries on, but your choice of load cases to
  run is not put back.
- Every study, run and save is recorded in `%LOCALAPPDATA%\EtabsMcp\audit.log`.

## 9. Tools

| Tool | What it does |
|---|---|
| `etabs_status` | Connection, file, units, lock state, last analysis time, whether design results exist |
| `model_summary` | Stories, object counts, materials, sections |
| `list_loads` | Patterns, cases, combinations |
| `list_tables` | Find tables by name |
| `describe_table` | Columns and units of a table |
| `read_table` | Any table, with filters (including `in`), grouping, sorting, paging, an ETABS group and kN output |
| `get_results` | Base reactions, story drifts, forces, torsion ratios and stiffness, modal periods and mass |
| `get_frame_forces` | P, V2, V3, T, M2, M3 along chosen frames |
| `get_member_info` | What a member is and what supports it: section, clear length, releases, modifiers, connected frames and walls |
| `design_summary` | Concrete design: failed members grouped, governing results, framing type overwrites |
| `seismic_check` | Spectrum against static base shear, drifts, torsion ratios, modal mass |
| `torsion_diagnosis` | Why the building twists: coupled modes, mass to stiffness gap, what each wall and column line carries, likely causes |
| `study_options` | Study mode: try changes on separate copies and compare |
| `study_status` | Study mode: progress of the study |
| `run_analysis` | Operate mode: run chosen load cases |
| `analysis_status` | Operate mode: progress of that run |
| `save_model_as` | Operate mode: save to a new file |

## 10. Problems

| Message or symptom | What to do |
|---|---|
| "ETABS is not running" | Open ETABS and a model |
| "could not be reached" | Wait for ETABS to finish loading. Restart it without administrator rights |
| "did not answer within 60 seconds" | Close any dialog open in ETABS. For large tables, name fewer load cases |
| "check the analysis has been run" | Run the analysis in ETABS |
| Claude does not use the tools | Start a new Claude session and mention "etabs" in the question |
| Wrong model | Close the other ETABS windows |
| "Refused: ETABS has ... open" | Claude named another model. Check which one you mean |
| "the analysis ... is still running" or "the study ... is still running" | Wait for it to finish |
| "the model has unsaved changes" | Save the model in ETABS, to the same file, then ask again |

**Turn it off:** `claude mcp remove etabs -s user`

## 11. Update after code changes

Claude can stay open. Add `-Mode study` or `-Mode operate` if you use that mode:

```powershell
cd D:\pratheba\github\etabs-mcp
powershell -ExecutionPolicy Bypass -File .\update.ps1
```

Then restart Claude. Each version goes into its own folder under
`publish\releases`, and the newest three are kept.

**Tests.** The first command needs no ETABS. The second needs an analysed and
designed model open:

```powershell
dotnet test --filter "Category!=Live&Category!=Operate&Category!=Study"
dotnet test --filter "Category=Live"
```

The operate and study tests run the analysis and save files. **Use a copy of a model**:

```powershell
$env:ETABS_MCP_TEST_MODEL = "D:\path\to\copy.EDB"
dotnet test --filter "Category=Operate"
dotnet test --filter "Category=Study"
```

If several ETABS windows are open, also set `$env:ETABS_MCP_TEST_PID` to the
process number of the one with the copy.
