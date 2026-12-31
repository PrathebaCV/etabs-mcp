# ETABS MCP

A local MCP server that lets Claude read the model open in ETABS 22 on Windows.
It is read-only by default. Optional modes can compare design options on separate
copies, run the analysis and save to a new file. It cannot edit the open model.

- [User guide](doc/user-guide.md)
- [Design](doc/design.md)

Building needs the .NET 10 SDK and an ETABS 22 installation, which supplies
`ETABSv1.dll`. That file belongs to CSI and must not be committed.
