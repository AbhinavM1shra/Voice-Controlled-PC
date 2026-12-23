# Assistant.App: the new windows

The main window and set-up, made from the design in [design/ui-v8](../../design/ui-v8). This is stage 1: everything works, but
with pretend data. It has no engine, microphone, camera or network, and it saves nothing.

## Start it

From the folder with `Assistant.slnx`, in PowerShell:

```powershell
dotnet run --project src/Assistant.App
```

If .NET is in your user folder, first type `$env:DOTNET_ROOT="$env:USERPROFILE\.dotnet"` and use
`& "$env:DOTNET_ROOT\dotnet.exe"` in place of `dotnet`.

## Look at one screen

A screen has the name of its file in `design/ui-v8`:

```powershell
dotnet run --project src/Assistant.App -- --screen settings/04-general
dotnet run --project src/Assistant.App -- --screen set-up/01-welcome
```

In a Debug build, Ctrl+Shift+D opens a list of everything that can go wrong in set-up. A Release build doesn't have it.

## Make pictures of all screens

```powershell
dotnet run --project src/Assistant.App -- --screens logs/pictures
dotnet run --project src/Assistant.App -- --screens logs/pictures-150 --scale 150
```

This draws every screen in light and dark. Next to each picture is a second one, ending in `.compare.png`, with the design
on the left and ours on the right.

## Change a colour

Every colour has a name, such as `Brush.Primary.Base`, and is in three files:

- [Colors.Light.xaml](../Assistant.Theme/Colors.Light.xaml)
- [Colors.Dark.xaml](../Assistant.Theme/Colors.Dark.xaml)
- [Colors.HighContrast.xaml](../Assistant.Theme/Colors.HighContrast.xaml), where it is always one of Windows' own colours

Change it there and nowhere else: the pages only use the names. A new name must be in all three files, or a test fails.
Text sizes are in [Type.xaml](../Assistant.Theme/Type.xaml), and corners, widths and gaps in
[Shape.xaml](../Assistant.Theme/Shape.xaml). Make the pictures again to see what changed.

## Where things are

| What | Where |
|---|---|
| Everything that is made up. The engine takes its place later | [Pretend](Pretend) |
| What the pages show and do | [ViewModels](ViewModels) |
| The pages of the main window | [Pages](Pages) |
| The windows that open on top | [Dialogs](Dialogs) |
| Set-up, and what can go wrong in it. The files are named like the design's | [SetUp](SetUp), [SetUpProblems](SetUpProblems) |
| The app's name, which is not decided yet | [AppInfo.cs](AppInfo.cs) |
| Buttons, switches, cards and all other controls | [Assistant.Theme/Controls](../Assistant.Theme/Controls) |
| The tests. They compare every screen with the design | [Assistant.App.Tests](../../tests/Assistant.App.Tests) |
