# ETABS MCP

A local MCP server that lets Claude read the model open in ETABS 22 on Windows.
It is read-only by default. Optional modes can compare design options on separate
copies, run the analysis and save to a new file. It cannot edit the open model.

- [User guide](doc/user-guide.md)
- [Design](doc/design.md)

Building needs the .NET 10 SDK and an ETABS 22 installation, which supplies
`ETABSv1.dll`. That file belongs to CSI and must not be committed.

## Disclaimer

This is an unofficial project. It is not made, endorsed or supported by Computers
and Structures, Inc. (CSI). ETABS is a product of CSI, and you need your own licence
for it.

Results can be wrong or incomplete, and an AI can misread them. This tool does not
replace engineering judgement or a design code check. A qualified engineer must check
every result before it is used. Work on a copy of your model and keep backups.

It has been tested only with ETABS 22.7 and one building model.

What the tools read from your model is sent to your AI provider. Check that this is
allowed for your project.

## Licence

Copyright 2026 Pratheba Chandramohan. Licensed under the [Apache License 2.0](LICENSE),
which provides the software as is, without warranty.
