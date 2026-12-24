# Keyzx

Keyzx is a compact .NET 8 WPF utility for remapping letter keys and `Space` in **osu! stable** or **osu! lazer**.

## Run

```bash
dotnet restore
dotnet build
dotnet run
```

## Features

- Automatic osu! process detection; no manual process selection is required.
- Configurable `Key 1` and `Key 2` bindings.
- Global `F8` pause/resume shortcut.
- Light and dark themes.
- Tray menu with **Show / hide**, update controls, and **Quit**.
- GitHub Releases updates with SHA256 verification and staged installation.

## Controls

- Click the large status circle or press `F8` to pause or resume.
- Use the close button to minimize Keyzx to the tray.
- Open **Settings** to change key bindings or check for updates.

## Windows note

`SendInput` can be blocked by UIPI when the target process runs with different integrity privileges. Run Keyzx and osu! with the same privilege level.
