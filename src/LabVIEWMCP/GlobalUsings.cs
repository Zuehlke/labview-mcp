// `File` and `Directory` are the guarded ones everywhere in this project: an alias is found before
// the System.IO that ImplicitUsings imports. Why: Infra/NetworkPaths.cs.
// System.IO.File is named in full only in the classes below NetworkPaths; NetworkPathSourceTests
// fails on any other use.
global using File = LabVIEWMcp.Infra.GuardedFile;
global using Directory = LabVIEWMcp.Infra.GuardedDirectory;
