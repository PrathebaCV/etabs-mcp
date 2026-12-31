# ETABS MCP Server: Design

Status: **Approved; phases 0 and 1 built** | Date: 2026-12-31

## 1. Goal

Let an MCP client (Claude Code, Claude Desktop) inspect and operate the ETABS
application running on the same Windows machine: read the model, extract results,
run analysis, and make controlled edits.

**Not in scope for v1:** remote or multi-user access, replacing engineering
review, controlling the ETABS GUI by mouse and keyboard, SAP2000 and SAFE.

## 2. API access: what was tested

Tested on 2026-12-31 against a running ETABS with a real, analysed model open.
All calls were read-only.

| Check | Result |
|---|---|
| ETABS version | 22.7.0 Ultimate, API version 2.01 |
| Attach to running instance | Works (about 8 ms) |
| Model info, units, lock state | Works |
| Stories, points, frames, areas, materials, loads, combos | Works (under 20 ms per call; 8 stories, 709 points, 781 frames, 284 areas) |
| Analysis case status | Works (12 of 12 finished) |
| List database tables | Works (168 available, 98 flagged as importable in some form; 0.8 s) |
| Read `Story Definitions` | Works (8 rows, 0.26 s) |
| Read `Modal Periods And Frequencies` | Works (25 rows, 0.06 s) |
| Read `Story Drifts` | Works (957 rows, 0.7 s) |

**Not tested yet:** any write, unlocking, running analysis, saving, starting
ETABS from the API.

**Phase 0 result:** the API also works from .NET 10 on an STA thread, so the
.NET Framework fallback in section 3 is not needed.

### How access works

ETABS exposes its API (the "OAPI") through `ETABSv1.dll`, in the ETABS install
folder. A client attaches to the running program and gets a `SapModel` object,
from which everything else is reached:

```csharp
cHelper helper = new Helper();
cOAPI etabs = helper.GetObject("CSI.ETABS.API.ETABSObject");
cSapModel model = etabs.SapModel;
string file = model.GetModelFilename(true);
```

The full reference is `CSI API ETABS v1.chm`, in the same folder. Most calls
return `0` for success and pass data back through `ref` parameters.

## 3. Architecture

```
Claude  <-- stdio (MCP) -->  etabs-mcp.exe  <-- ETABSv1 / COM -->  ETABS.exe
                              |- Tools        MCP tool definitions
                              |- Safety       mode, confirmation, backup, audit log
                              |- Dispatcher   one dedicated thread for ETABS calls
                              `- Connection   attach, detect closed, reattach
```

- **Local stdio process.** The MCP client starts it. It opens no network port.
- **Attach, do not launch.** v1 works with the ETABS the user already has open.
- **One call at a time.** All ETABS calls go through a single STA thread, so
  parallel tool requests cannot interleave.
- **Attach per operation.** Attaching is cheap, and this copes with ETABS being
  closed and reopened.

### Technology: C# on .NET 10 (recommended)

| | C# / .NET | Python + comtypes |
|---|---|---|
| API binding | Typed, using CSI's own DLL | Late-bound; `ref` arrays are awkward |
| MCP SDK | Official `ModelContextProtocol` package | Official `mcp` package |
| Installed here | .NET 10 runtime yes, SDK no | No |
| Deployment | One executable | Python environment |

C# fits because the API is a .NET assembly and compile-time signatures catch
mistakes across its 135 interfaces. `ETABSv1.dll` is referenced from the local
install and is never committed to the repository.

**Fallback:** if phase 0 shows the DLL does not work under .NET 10, target
.NET Framework 4.8, where access is already proven, subject to checking MCP SDK
support there.

## 4. Tools

A small set of clear tools, plus generic table access for breadth. The database
tables cover most of the model and results without one tool per API method.

### Read (always available)

| Tool | Purpose |
|---|---|
| `etabs_status` | Connection, version, file, units, lock state, server mode |
| `model_summary` | Stories, object counts, materials, sections |
| `list_loads` | Load patterns, cases, combinations, case status |
| `list_tables` | Search available tables by name |
| `describe_table` | Fields, units, whether importable |
| `read_table` | Rows with field selection, filters and paging |
| `get_results` | Shortcuts: base reactions, story drifts, story forces, modal |
| `get_frame_forces` | Forces for named frames and chosen cases or combos |
| `get_member_info` | Section, clear length, releases, modifiers, and what supports each end |
| `design_summary` | Concrete design errors grouped, governing results, overwrites |
| `seismic_check` | Spectrum against static shear, drift, torsion, modal mass |

### Operate (needs `operate` mode)

| Tool | Purpose |
|---|---|
| `run_analysis` | Run selected cases and report status |
| `save_model_as` | Save to a new file; never overwrites |

### Edit (needs `edit` mode)

| Tool | Purpose |
|---|---|
| `unlock_model` | Unlock for editing. **Discards analysis results** |
| `preview_table_edit` | Validate a proposed change and show a before/after diff |
| `apply_table_edit` | Apply a previewed change and return the import log |
| `save_model` | Save over the current file, after a backup |

Object-level tools (add frame, assign section, assign load) come after table
editing has proved reliable. There will be no "run arbitrary API code" tool,
because it would bypass every safeguard below.

### Response rules

- Every numeric result states its units.
- `read_table` returns 100 rows by default, with the total count and a next-page
  marker, so large tables do not flood the model's context.
- Errors say what failed and what to do next, for example "Model is locked".
- A non-zero ETABS return code is always reported as a failure.

## 5. Safety

ETABS models are engineering deliverables, and the API has no undo call that we
have found. The server therefore enforces these rules itself:

1. **Read-only by default.** `operate` and `edit` are enabled by a startup
   setting that the AI cannot change.
2. **Two-step edits.** `preview` returns a one-time token tied to the exact
   change and the open file. `apply` requires it.
3. **Backup before the first edit.** The saved `.EDB` is copied to a local
   backup folder. If the model has unsaved changes the copy will not contain
   them, so the user is asked to save first.
4. **Unlock is explicit.** No tool unlocks the model as a side effect.
5. **File check.** A write is refused if the open file differs from the one the
   operation was prepared for.
6. **State restored.** Units and display selections changed for a read are put
   back afterwards.
7. **Audit log.** Each operate or edit call is logged locally with time,
   arguments and outcome.

The MCP client's own approval prompt is an additional layer, not a replacement.

Model data returned by tools is sent to the AI provider as part of the
conversation. Check that this is acceptable for client projects.

### Found while building

- ETABS keeps two load case selections: one for API results and one for tables.
  A results call such as `FrameForce` overwrites the table selection with the API
  one, so the server saves and restores both.
- Reading an empty selection returns code 1 with a count of 0. This is not an error.
- Each Claude session starts its own server, so a named mutex stops two servers
  from changing the selection at the same time.
- ETABS ignores a group name it does not know and returns every row, so the server
  checks the name first.
- Asking ETABS for only the columns needed gives the same rows with less data.
- ETABS lists only the frames that end at a joint. A beam can also rest on the middle
  of a girder or run over a column, so `get_member_info` checks geometry as well.
- Displacement ratios across the loaded direction are large but meaningless, so
  `seismic_check` reports only the ratio in the direction of the load.

## 6. Risks

| Risk | Mitigation |
|---|---|
| DLL behaves differently on .NET 10 | Test first, in phase 0 |
| Open dialog in ETABS blocks API calls | Timeout and a clear message; no automatic retry of writes |
| Long analysis exceeds client timeout | Start, return at once, and poll with `etabs_status`; needs a test of whether status is readable during a run |
| ETABS and the server run at different privilege levels | Detect the failed attach and explain it |
| Several ETABS instances open | v1 refuses writes and asks the user to leave one open |
| Models in cloud-synced folders | Keep backups outside the synced folder |
| AI misreads results | Always return units, case and combo names, and source table |

## 7. Plan

| Phase | Deliverable | Done when |
|---|---|---|
| 0. Spike | Console app on .NET 10 | It attaches and reads one table |
| 1. Read-only server | All read tools, registered in Claude Code | Values match ETABS on screen |
| 2. Operate | Analysis, save-as | Works on a copy of a model |
| 3. Edit | Preview/apply, unlock, backup, audit log | An edit is applied and the backup restores on a copy |
| 1b. Review tools | Member, design and seismic summaries; grouping (built 2026-12-31) | Values match the tables and the API |
| 4. Extend | Object tools, design checks, reports | Driven by actual use |

Unit tests cover paging, filters, tokens and modes against a fake ETABS
interface. Integration tests use a small sample model, never a live project.

**Setup needed:** .NET 10 SDK and Git. Neither is currently installed.

```
etabs-mcp/
|- doc/design.md
|- src/EtabsMcp/          Tools, Safety, Dispatcher, Connection
|- tests/EtabsMcp.Tests/
`- README.md
```

## 8. Existing projects

Several ETABS MCP servers are already listed publicly, including
[mdvaleed7/ETABS-mcp](https://glama.ai/mcp/servers/mdvaleed7/ETABS-mcp) (Python),
[EtabSharp](https://deepwiki.com/tadodev/EtabSharp/7-mcp-server) (C#) and
[moha2005269/etabs-mcp](https://mcpservers.org/servers/moha2005269/etabs-mcp).
Only their listings were looked at, not their code. Building our own gives
control over the safety rules in section 5. If speed matters more, evaluating
one of these is a reasonable alternative.

## 9. Decisions

All recommendations below were accepted on 2026-12-31. Item 4 is still open.

1. **Build or adopt?** Recommended: build, for the safety controls.
2. **Language?** Recommended: C# on .NET 10.
3. **First release scope?** Recommended: read-only (phases 0 and 1).
4. **Which tasks matter most?** For example drift checks, reaction summaries, or
   load combination setup. This sets the order of the `get_results` shortcuts.
5. **ETABS versions?** Recommended: version 22 only for now.
