# Developer tool: the probe

Command-line tool for testing autosplitters, files and the memory engine (not shipped in release packages).

## Commands

```sh
dotnet run --project src/LinuxSplit.Probe -- self-test               # all automated tests
dotnet run --project src/LinuxSplit.Probe -- find re9.exe
dotnet run --project src/LinuxSplit.Probe -- probe re9.exe           # reads the MZ header of the game module
dotnet run --project src/LinuxSplit.Probe -- probe-pid <PID> <module>
dotnet run --project src/LinuxSplit.Probe -- read-u32 <PID> <hex-address>
dotnet run --project src/LinuxSplit.Probe -- scan re9.exe "4D 5A ?? 00"
dotnet run --project src/LinuxSplit.Probe -- scan-pid <PID> <module> <pattern>
dotnet run --project src/LinuxSplit.Probe -- parse-asl file.asl ...  # parse and summarise; never executes
dotnet run --project src/LinuxSplit.Probe -- find-asl re9            # ASL state("re9") -> re9.exe under Proton
dotnet run --project src/LinuxSplit.Probe -- scan-rel re9 3 "48 8b 05 ?? ?? ?? ??"   # Uhara ScanRel
dotnet run --project src/LinuxSplit.Probe -- read-string <PID> <hex-base> 64 utf16 0x10 0x14
```

Memory access is read-only (`process_vm_readv`). An access denial is a security boundary: do not run LinuxSplit as
root or lower `kernel.yama.ptrace_scope` globally.

## Layout

```
src/LinuxSplit.Probe/          console prototype
  Program.cs                   CLI, /proc process and mapping discovery
  MemoryAccess.cs              typed reads, pointer chains
  SignatureScan.cs             wildcard signature scanning
  MemoryWatcher.cs             watchers with change detection and recovery
  RelativeScan.cs              PE sections, rel32 / ScanRel
  MemoryStrings.cs             bounded string reads (LiveSplit semantics)
  TestMemory.cs                guard-page buffers for self-tests
  Asl/                         ASL parser (namespace LinuxSplit.Asl)
.github/workflows/ci.yml       CI (restore, build, self-test)
reference/                     local third-party reference files (git-ignored)
```

## Documentation

- [ROADMAP.md](../../ROADMAP.md): phases and goals
- [CHANGELOG.md](../../CHANGELOG.md)
- [THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md)

The project is intended to be open source; a license has not been chosen yet.
