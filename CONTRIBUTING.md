# Contributing to Drydock

How to report a bug, try a version that is not released yet, and build Drydock from source.

## Reporting bugs

Open an issue on [GitHub](https://github.com/VanirDev/se-drydock/issues) with the Pulsar log
(`%AppData%\Pulsar\Legacy\info.log`) and the game log attached. When testing a pre-release
version, say which branch and commit you ran (`git log -1 --oneline`, or the date of the ZIP
download).

## Testing pre-release versions

Changes land on the `main` branch before they are released, and work in progress lives on other
branches. To try either, run Drydock from a local copy of this repository. Pulsar can compile it
from source itself, so a tester needs neither the .NET SDK nor an IDE.

### 1. Get the source

With Git:

```sh
git clone https://github.com/VanirDev/se-drydock.git
cd se-drydock
git switch <branch>   # optional: a branch other than main
```

Later, `git pull` updates it to the newest commit of that branch.

Without Git: open the [repository](https://github.com/VanirDev/se-drydock), choose the branch
from the branch menu, then **Code > Download ZIP** and extract it somewhere it can stay (for
example `Documents\se-drydock`). To update, download it again and replace the folder's contents.

Either way, the folder you end up with is the one holding `Drydock.xml`.

### 2. Load it in Pulsar

1. Start Pulsar with the `-sources` option, which turns on the **Sources** dialog. For a
   shortcut, add it to the shortcut's target after the program's path.
2. In **Sources**, add the folder from step 1 as a development folder.
3. In the plugin list, enable the development folder. If it doesn't show as Drydock, double click
   it and choose `Drydock.xml` from the folder.
4. If you also have Drydock from PluginHub or a `Local` build enabled, disable those: only one copy
   may be loaded at a time.
5. Start the game. Pulsar compiles the plugin as the game starts, the same way it compiles
   released plugins for players, so this is also the way to check a build before it is released.

After updating the folder, restart the game to load the new version. If the plugin fails to
compile, the reason is in the Pulsar log (`%AppData%\Pulsar\Legacy\info.log`).

Pulsar's **Profiles** can keep this setup as its own plugin list, so switching between the
pre-release and the released version is one click.

### Building it yourself instead

Developers can also build with `dotnet build` as described in [Building](#building), with
`<Pulsar>` set so each build is copied into Pulsar's `Local` plugin folder. Enable it under the
local plugins in Pulsar's plugin list, again with no other copy of Drydock enabled.

## Building

Prerequisites:

- [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), plus the
  [.NET Framework 4.8.1 Developer Pack](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net481)
  on Windows
- A Space Engineers 1.211+ install (only its `Bin64` folder is needed to compile)

The game is located automatically through Steam. To point the build at a different `Bin64`
folder, create `Directory.Build.props.user` in the repository root (it is not committed):

```xml
<Project>
  <PropertyGroup>
    <Bin64>C:\path\to\SpaceEngineers\Bin64</Bin64>
    <!-- Optional: deploy each build into Pulsar's Local plugin folder -->
    <Pulsar>$(APPDATA)\Pulsar</Pulsar>
  </PropertyGroup>
</Project>
```

Then run `dotnet build`. On Windows this builds both `net48` (Pulsar `Legacy`) and `net10.0`
(Pulsar `Interim`); elsewhere it builds `net10.0` only.

Restart the game after each build: Pulsar loads plugins only when the game starts.
