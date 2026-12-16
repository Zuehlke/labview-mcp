# Network paths: which other machines the server contacts

Since 2026-12-16 a path that names another machine (`\\server\share\...`, `//server/share/...`,
`\\?\UNC\...`) is opened only where the USER named that machine. Where a file names it, the path is
treated as missing and listed in the answer.

## 1. Why

A `.lvproj`, `.lvlib`, `.lvclass`, VI, AIXML document or build contract can carry such a path where a
neighbouring file belongs, and `Path.Combine` and `os.path.join` drop their base for it. Asking
Windows whether the file EXISTS is already enough: it connects and signs in with the user's account.
So reading a project from somebody else let that project choose a server which then received the
user's NTLM response - from read-only tools, without a prompt.

Measured with a project whose one library lies on `192.0.2.x` (an address reserved for documentation,
which never answers): `lvai_describe_project` took 21.5 s before the change, waiting for the server,
and 0.4 s after it, with the path in the answer. `lvai_validate_aixml` with
`aiXmlFilePath: "http://127.0.0.1:8123/x.xml"` sent `GET /x.xml` to that listener before and nothing
after: `XDocument.Load(string)` takes a URL, not only a path.

## 2. What is opened

| named by | opened |
|---|---|
| an argument of the call, as a whole value, a line or an element of a comma list | yes, and everything on the same `\\server\share` |
| the project LabVIEW has active | its share, for calls that ask LabVIEW for it |
| the server's command line | its share, for the process |
| where the server lives: profile, temp folder, its own folder, program folders, `LABVIEWMCP_*`, `labviewExe` and `labviewPref` | yes |
| `allowedNetworkHosts` in the settings file | yes |
| a file, a document or the text of a JSON argument | no |

So a project ON a share works as it did: name it in `projectPath`. A mapped drive letter (`Z:\`) is a
local path here. The server name counts as it is written: `\\nas` and `\\nas.company.local` are two.

A library on another server is allowed by the user, in `%USERPROFILE%\.labviewmcp\settings.json`:

```json
{ "allowedNetworkHosts": ["nas", "\\\\files\\LabVIEW"] }
```

`"nas"` allows every share of that server, `\\files\LabVIEW` this one. The file is read when a network
path comes up, so no restart is needed. The server never writes the entry, and neither does an agent.

## 3. What the answer says

`networkPathsNotOpened` with `count`, `paths` (at most 20) and a `note`. `ok` is not changed: what
depends on the path is reported by the tool as it reports any missing file.

## 4. Where it is enforced

Not at each of the 700 `File.Exists`, but below them:

- `Infra/NetworkPaths.cs` has the rules. `File` and `Directory` mean `GuardedFile` and
  `GuardedDirectory` in the whole project (`GlobalUsings.cs`), and XML files load through `XmlFile`.
  `NetworkPathSourceTests` fails on a line that goes around them.
- `scripts/aixml-pylabview/netguard.py` is the Python half with the same rules. It wraps `open`,
  `os.stat`, `os.path.exists` and their kin, so pylabview itself is covered and stays as upstream
  wrote it. The worker gets the allowed shares with each request, a process of its own starts through
  `netguard.py <script>`. A worker that refused a path is replaced after the call, because the
  composer remembers a callee it could not read.
- A script started by hand has no list and is not guarded.

## 5. What it does not cover

- **LabVIEW itself.** A project, class or VI opened in LabVIEW loads its links as LabVIEW does, network
  paths included. `lvai_check_links` and `lvai_describe_project` read the files first, without LabVIEW.
- A junction or symbolic link on a local disk that leads to a share.
- Absolute or `..` paths on the LOCAL disk that a library or class lists.

## 6. How LabVIEW stores such a path

A path to a share is a `PTH0` of TYPE 3, with server and share in its FIRST component. LabVIEW 2026
saved this for a local VI calling `\\localhost\C$\Temp\LinkProbeFar\lib\Remote Scale.vi` (2026-12-16):

    PTH0 00000039 0003 0005 | \\localhost\C$ | Temp | LinkProbeFar | lib | Remote Scale.vi

(0 is an absolute path with a drive or a root such as `<vilib>`, 1 a relative one.) The composer wrote
type 0 with server and share apart until that day, and LabVIEW answered "SubVI is missing" for every
local VI that calls one on a share; a path CONSTANT to a share was written as a relative path. Both, the
DLL and .NET links and `pylv-retarget-subvi.py --path` now go through `resolve.absolute_ref`. The link
is byte for byte LabVIEW's, and such a VI ran. A DLL or assembly on a share was not run. Caller and
callee on the SAME share keep their relative link, which always worked.
