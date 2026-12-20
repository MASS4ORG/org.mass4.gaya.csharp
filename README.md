# Gaya C# brick

This studio brick contributes the dotRush C# language server and the netcoredbg debug adapter through Gaya.Sdk. Install a compatible text editor brick for language features and a DAP client for debugging.

Build a Release precast with `dotnet build Brick~/Source/Gaya.CSharp/Gaya.CSharp.csproj -c Release -m:1 -nodeReuse:false -p:UseSharedCompilation=false`. The local Gaya checkout is used when available; `-p:GayaDir=<path>` overrides it. Package builds require MASS4.Gaya.Sdk 5.15.0 with these contracts, which may not yet be published.

Add `"org.mass4.gaya.csharp": "file:<absolute path to this brick>"` to the studio manifest's brick dependencies, alongside the text editor brick. Restart Studio. In Settings > C#, optional absolute paths select a dotnet executable, DotRush.dll, and a debugger executable. Empty paths use dotnet from PATH and lazily install pinned tools under `~/.gaya/tools` when a language or debug session starts. A .NET SDK and runtime 10 or newer must be available in the selected dotnet installation; the pinned dotRush release rolls forward to newer runtimes. Active downloads show progress in the status bar and can be cancelled by the client.

Managed netcoredbg builds cover Windows x64, Linux x64/arm64, and macOS arm64. On other platforms configure a compatible debugger executable. A launch configuration is suggested for every application project of the solution: it builds that project with a `dotnet build` task first and starts the assembly MSBuild reports as its target path. The generic launch template requires replacing `<target>.dll` with the built application; an attach configuration needs its process id set. dotRush uses the workspace's published solution and reloads when workspace properties change. If the host publishes no solution, dotRush uses its own workspace discovery.

Solution-wide analysis starts a second dotRush for the published solution or project, restores it only when a project was never restored, and stops the server afterwards.

Build tests with `dotnet build Brick~/Tests/Gaya.CSharp.Tests/Gaya.CSharp.Tests.csproj -m:1 -nodeReuse:false -p:UseSharedCompilation=false`, then run `dotnet Brick~/Tests/Gaya.CSharp.Tests/bin/Debug/net11.0/Gaya.CSharp.Tests.dll --output Minimal`.
