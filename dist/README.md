# EDMW Mod Studio distribution

**[Download the latest release for Windows](https://github.com/ottelo9/EDMW-Mod-Studio/releases/latest)**

The compiled application is a GitHub release asset. It is not committed to Git, so a source clone contains this README but does not contain the executable. The download is named `EDMW.Mod.Studio.exe`; run it directly or rename it to `EDMW Mod Studio.exe`.

To generate the executable locally, run this from PowerShell in the repository root:

```powershell
.\build.ps1
```

The build writes:

```text
dist\EDMW Mod Studio.exe
```

The executable is self-contained and runs on 64-bit Windows 10 or later. See the [project README](../README.md) for build prerequisites, setup, and usage.
