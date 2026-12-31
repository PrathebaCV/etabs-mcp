# ETABS MCP: User Guide

Version 0.2 (read-only). Ask Claude questions about the model open in ETABS.

This version **cannot** edit, unlock, analyse or save your model.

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
claude mcp add --scope user etabs -- D:\pratheba\github\etabs-mcp\publish\etabs-mcp.exe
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
- **Cantilevers** are worked out from geometry, supports and end releases. Slabs
  are not counted as support, and the result is a hint to check, not a design check.
- Check important values in ETABS before using them in a design or report.

## 7. What it touches in ETABS

To read a chosen load case, the server briefly changes which cases ETABS outputs
results for, then puts your selection back. If that ever fails, the answer
includes a warning and you can reselect them in Show Tables. The model itself
is not changed.

## 8. Tools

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

## 9. Problems

| Message or symptom | What to do |
|---|---|
| "ETABS is not running" | Open ETABS and a model |
| "could not be reached" | Wait for ETABS to finish loading. Restart it without administrator rights |
| "did not answer within 60 seconds" | Close any dialog open in ETABS. For large tables, name fewer load cases |
| "check the analysis has been run" | Run the analysis in ETABS |
| Claude does not use the tools | Start a new Claude session and mention "etabs" in the question |
| Wrong model | Close the other ETABS windows |

**Turn it off:** `claude mcp remove etabs -s user`

## 10. Rebuild after code changes

Close all Claude sessions first, because a running server locks its files.

```powershell
cd D:\pratheba\github\etabs-mcp
dotnet publish src\EtabsMcp -c Release -o publish
```

Tests. The second command needs ETABS open with an analysed model that has
beams or columns, a finished static case and at least one combination:

```powershell
dotnet test --filter "Category!=Live"
dotnet test --filter "Category=Live"
```
